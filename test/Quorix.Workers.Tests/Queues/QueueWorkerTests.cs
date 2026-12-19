// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;
using Quorix.Workers.Queues;

namespace Quorix.Workers.Tests.Queues;

public sealed class QueueWorkerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAcceptedWriteWhoseHomeRowHasNotLanded_WhenProcessed_ThenTheMessageIsCompletedAndADelayedCopyIsQueued()
    {
        // Arrange
        using WorkerHost host = new();
        InMemoryAcceptedQueue queue = host.Resolve<InMemoryAcceptedQueue>();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, NewId()), 1, ContentHash.Of("{}"u8), host.Time.GetUtcNow());
        await queue.EnqueueAsync(write, null, Ct);
        AcceptedWriteWorker worker = host.AcceptedWorker();

        // Act
        int received = await worker.ProcessBatchAsync(Ct);
        int visibleAtOnce = (await queue.ReceiveAsync(32, TimeSpan.Zero, Ct)).Count;
        host.Time.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        IReadOnlyList<QueueMessage<AcceptedWrite>> later = await queue.ReceiveAsync(32, TimeSpan.Zero, Ct);

        // Assert
        received.ShouldBe(1);
        visibleAtOnce.ShouldBe(0, "the original is completed and its copy is delayed");
        later.ShouldHaveSingleItem().Body.ShouldBe(write);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4010 && e.Message.Contains("deferred", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenABatchWithAMessageThatAlwaysThrows_WhenProcessedUntilTheDeliveryLimit_ThenTheOtherCompletesAtOnceAndTheFailingOneIsPoisonedWithALogLine()
    {
        // Arrange: an agent is not a replayable node (the handler throws); an absent write past its window is discarded.
        using WorkerHost host = new();
        InMemoryAcceptedQueue queue = host.Resolve<InMemoryAcceptedQueue>();
        AcceptedWrite bad = new(new NodeRef(NodeType.Agent, NewId()), null, ContentHash.Of("{}"u8), host.Time.GetUtcNow());
        AcceptedWrite good = new(new NodeRef(NodeType.Critique, NewId()), null, ContentHash.Of("{}"u8), host.Time.GetUtcNow() - ReplayAcceptedWriteHandler.AbandonAfter - TimeSpan.FromMinutes(1));
        await queue.EnqueueAsync(bad, null, Ct);
        await queue.EnqueueAsync(good, null, Ct);
        AcceptedWriteWorker worker = host.AcceptedWorker();

        // Act
        List<int> received = [];
        for (int delivery = 0; delivery <= WorkerHost.MaxDequeueCount; delivery++)
        {
            received.Add(await worker.ProcessBatchAsync(Ct));
            host.Time.Advance(host.Settings.VisibilityTimeout + TimeSpan.FromSeconds(1));
        }

        // Assert
        received.ShouldBe([2, .. Enumerable.Repeat(1, WorkerHost.MaxDequeueCount - 1), 0]);
        queue.Poisoned.ShouldBe([bad]);
        host.Logs.Entries.Count(e => e.EventId == 4010 && e.Message.Contains("discarded", StringComparison.Ordinal)).ShouldBe(1);
        host.Logs.Entries.Count(e => e.EventId == 4012 && e.Level == LogLevel.Error).ShouldBe(WorkerHost.MaxDequeueCount);
        host.Logs.Entries.Where(e => e.EventId == 4013).ShouldHaveSingleItem().Message.ShouldContain(bad.Node.ToString());
    }

    [Fact]
    public async Task GivenAVisibilityWalkMarkedInTheOutbox_WhenItsStepIsProcessed_ThenTheMessageIsCompletedAndTheEntrySettled()
    {
        // Arrange: an owner with no agents, so its walk is one step.
        using WorkerHost host = new();
        NodeRef owner = new(NodeType.Owner, NewId());
        IVisibilityOutbox outbox = host.Resolve<IVisibilityOutbox>();
        VisibilityMark mark = await outbox.MarkAsync(owner, null, true, host.Time.GetUtcNow(), Ct);
        InMemoryVisibilityQueue queue = host.Resolve<InMemoryVisibilityQueue>();
        await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, Ct);

        // Act
        int received = await host.VisibilityWorker().ProcessBatchAsync(Ct);

        // Assert
        received.ShouldBe(1);
        (await outbox.GetAsync(owner, null, Ct)).ShouldBeNull();
        (await queue.ReceiveAsync(32, TimeSpan.Zero, Ct)).ShouldBeEmpty();
        host.Logs.Entries.ShouldContain(e => e.EventId == 4010 && e.Message.Contains("settled", StringComparison.Ordinal));
    }

    private static QxId NewId() => new QxIdGenerator(TimeProvider.System, new QxIdGeneratorOptions { InstanceId = 9 }).NewId();
}
