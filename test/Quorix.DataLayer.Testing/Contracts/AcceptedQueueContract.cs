// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IAcceptedQueue"/> (<see cref="IWorkQueue{T}"/>) contract: at-least-once with visibility timeouts.</summary>
public abstract class AcceptedQueueContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly TimeSpan Visibility = TimeSpan.FromSeconds(1);

    private IAcceptedQueue Queue => Storage.Accepted;

    [Fact]
    public async Task GivenEmptyQueue_WhenReceiving_ThenNothingComes()
    {
        // Act
        IReadOnlyList<QueueMessage<AcceptedWrite>> received = await Queue.ReceiveAsync(5, Visibility, Ct);

        // Assert
        received.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenMessage_WhenReceivedAndCompleted_ThenItIsNotDeliveredAgain()
    {
        // Arrange
        AcceptedWrite write = Write(version: 3);
        await Queue.EnqueueAsync(write, null, Ct);

        // Act
        IReadOnlyList<QueueMessage<AcceptedWrite>> received = await Queue.ReceiveAsync(5, Visibility, Ct);
        await Queue.CompleteAsync(received.Single(), Ct);
        await Queue.CompleteAsync(received.Single(), Ct);
        await Storage.AdvanceAsync(Visibility * 2);

        // Assert
        received.Single().Body.ShouldBe(write);
        received.Single().DequeueCount.ShouldBe(1);
        (await Queue.ReceiveAsync(5, Visibility, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenReceivedMessage_WhenNotCompletedInTime_ThenItIsDeliveredAgainAndTheOldReceiptCannotDeleteIt()
    {
        // Arrange
        AcceptedWrite write = Write(version: null);
        await Queue.EnqueueAsync(write, null, Ct);
        QueueMessage<AcceptedWrite> first = (await Queue.ReceiveAsync(1, Visibility, Ct)).Single();

        // Act
        IReadOnlyList<QueueMessage<AcceptedWrite>> hidden = await Queue.ReceiveAsync(1, Visibility, Ct);
        await Storage.AdvanceAsync(Visibility);
        QueueMessage<AcceptedWrite> second = (await Queue.ReceiveAsync(1, Visibility, Ct)).Single();
        await Queue.CompleteAsync(first, Ct);
        await Storage.AdvanceAsync(Visibility);
        QueueMessage<AcceptedWrite> third = (await Queue.ReceiveAsync(1, Visibility, Ct)).Single();
        await Queue.CompleteAsync(third, Ct);
        await Storage.AdvanceAsync(Visibility);

        // Assert
        hidden.ShouldBeEmpty();
        second.Body.ShouldBe(write);
        second.DequeueCount.ShouldBe(2);
        third.DequeueCount.ShouldBe(3);
        (await Queue.ReceiveAsync(1, Visibility, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenDelayedMessage_WhenReceivedBeforeAndAfterTheDelay_ThenItAppearsOnlyAfter()
    {
        // Arrange
        await Queue.EnqueueAsync(Write(version: 1), TimeSpan.FromSeconds(2), Ct);

        // Act
        IReadOnlyList<QueueMessage<AcceptedWrite>> early = await Queue.ReceiveAsync(1, Visibility, Ct);
        await Storage.AdvanceAsync(TimeSpan.FromSeconds(2));
        IReadOnlyList<QueueMessage<AcceptedWrite>> late = await Queue.ReceiveAsync(1, Visibility, Ct);

        // Assert
        early.ShouldBeEmpty();
        late.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenMessageThatKeepsFailing_WhenDeliveredMoreThanTheMaximum_ThenItIsNoLongerDelivered()
    {
        // Arrange
        await Queue.EnqueueAsync(Write(version: 1), null, Ct);
        List<int> deliveries = [];

        // Act
        for (int i = 0; i <= Storage.QueueMaxDequeueCount; i++)
        {
            deliveries.AddRange((await Queue.ReceiveAsync(1, Visibility, Ct)).Select(m => m.DequeueCount));
            await Storage.AdvanceAsync(Visibility);
        }

        // Assert
        deliveries.ShouldBe(Enumerable.Range(1, Storage.QueueMaxDequeueCount));
        (await Queue.ReceiveAsync(1, Visibility, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenSeveralMessages_WhenReceivedInABatch_ThenEachIsDeliveredOnce()
    {
        // Arrange
        AcceptedWrite[] writes = [Write(1), Write(2), Write(null)];
        foreach (AcceptedWrite write in writes)
        {
            await Queue.EnqueueAsync(write, null, Ct);
        }

        // Act
        IReadOnlyList<QueueMessage<AcceptedWrite>> received = await Queue.ReceiveAsync(10, Visibility, Ct);

        // Assert
        received.Select(m => m.Body).ShouldBe(writes, ignoreOrder: true);
        received.Select(m => m.Receipt).Distinct().Count().ShouldBe(3);
    }

    private static AcceptedWrite Write(int? version) =>
        new(new NodeRef(version is null ? NodeType.Critique : NodeType.Thesis, Samples.NewId()), version, Samples.Hash(Samples.Unique()), Samples.Now);

    [Fact]
    public async Task GivenADelayLongerThanSevenDays_WhenEnqueuing_ThenItIsRejected()
    {
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => Queue.EnqueueAsync(Write(1), TimeSpan.FromDays(7).Add(TimeSpan.FromSeconds(1)), Ct));
        await Queue.EnqueueAsync(Write(1), TimeSpan.FromDays(7), Ct);
    }

    [Fact]
    public async Task GivenQuarantinedWrite_WhenEnqueuedAndReceived_ThenTheQuarantineRoundTrips()
    {
        // Arrange
        AcceptedWrite write = Write(version: 1) with { Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06") };
        await Queue.EnqueueAsync(write, null, Ct);

        // Act
        QueueMessage<AcceptedWrite> received = (await Queue.ReceiveAsync(1, Visibility, Ct)).Single();

        // Assert
        received.Body.ShouldBe(write);
        received.Body.Quarantine.ShouldBe(write.Quarantine);
    }

    [Theory]
    [InlineData(AcceptedAttestation.ReportEntry)]
    [InlineData(3)]
    [InlineData(AcceptedAttestation.WithdrawalEntry)]
    [InlineData(AcceptedAttestation.VerificationEntry)]
    public async Task GivenAWriteToAClaimsAttestations_WhenEnqueuedAndReceived_ThenItsAgentAndEntryRoundTrip(int entry)
    {
        // Arrange
        AcceptedWrite write = Write(version: null) with { Attestation = new AcceptedAttestation(Samples.NewId(), entry) };

        // Act
        await Queue.EnqueueAsync(write, null, Ct);
        QueueMessage<AcceptedWrite> received = (await Queue.ReceiveAsync(1, Visibility, Ct)).Single();

        // Assert
        received.Body.ShouldBe(write);
    }
}
