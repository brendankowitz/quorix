// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// Background bookkeeping: the visibility outbox (<see cref="IVisibilityOutbox"/>) and scheduled jobs' saved
/// positions (<see cref="IJobCheckpointStore"/>). The stores share one table between tests, so each test uses
/// subjects and job names of its own.
/// </summary>
public abstract class JobStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenPendingSubject_WhenCompletedWithItsToken_ThenItIsNoLongerPending()
    {
        // Arrange
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        VersionToken token = await Storage.VisibilityOutbox.MarkAsync(subject, Samples.Now, Ct);

        // Act
        PendingVisibility? read = await Storage.VisibilityOutbox.GetAsync(subject, Ct);
        bool settled = await Storage.VisibilityOutbox.CompleteAsync(subject, token, Ct);
        bool again = await Storage.VisibilityOutbox.CompleteAsync(subject, token, Ct);

        // Assert
        read.ShouldBe(new PendingVisibility(subject, Samples.Now, token));
        settled.ShouldBeTrue();
        again.ShouldBeFalse();
        (await Storage.VisibilityOutbox.GetAsync(subject, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenSubjectMarkedAgainAfterAWalkStarted_WhenTheWalkCompletesWithItsOldToken_ThenTheEntryStaysPending()
    {
        // Arrange
        NodeRef subject = new(NodeType.Owner, Samples.NewId());
        VersionToken first = await Storage.VisibilityOutbox.MarkAsync(subject, Samples.Now, Ct);
        VersionToken second = await Storage.VisibilityOutbox.MarkAsync(subject, Samples.Now.AddMinutes(1), Ct);

        // Act
        bool settled = await Storage.VisibilityOutbox.CompleteAsync(subject, first, Ct);

        // Assert
        settled.ShouldBeFalse();
        second.ShouldNotBe(first);
        (await Storage.VisibilityOutbox.GetAsync(subject, Ct))!.Version.ShouldBe(second);
    }

    [Fact]
    public async Task GivenPendingSubjects_WhenListedBeforeACutoff_ThenOnlyThoseMarkedByThenComeBackOldestFirst()
    {
        // Arrange: times far before any other test's, so the shared partition's other entries sort after them.
        DateTimeOffset start = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(Random.Shared.Next(1_000_000));
        NodeRef older = new(NodeType.Agent, Samples.NewId());
        NodeRef newer = new(NodeType.Owner, Samples.NewId());
        NodeRef late = new(NodeType.Agent, Samples.NewId());
        await Storage.VisibilityOutbox.MarkAsync(newer, start.AddSeconds(2), Ct);
        await Storage.VisibilityOutbox.MarkAsync(older, start.AddSeconds(1), Ct);
        await Storage.VisibilityOutbox.MarkAsync(late, start.AddSeconds(10), Ct);

        // Act
        IReadOnlyList<PendingVisibility> listed = await Storage.VisibilityOutbox.ListAsync(start.AddSeconds(5), 1000, Ct);

        // Assert
        List<NodeRef> mine = [.. listed.Select(p => p.Subject).Where(s => s == older || s == newer || s == late)];
        mine.ShouldBe([older, newer]);
    }

    [Fact]
    public async Task GivenAThesis_WhenMarked_ThenItIsRefused() =>
        await Should.ThrowAsync<ArgumentException>(() => Storage.VisibilityOutbox.MarkAsync(new NodeRef(NodeType.Thesis, Samples.NewId()), Samples.Now, Ct));

    [Fact]
    public async Task GivenSubjectsMarkedAndSettled_WhenTheRegistryIsPagedThrough_ThenEachIsListedOnce()
    {
        // Arrange
        NodeRef settled = new(NodeType.Agent, Samples.NewId());
        NodeRef pending = new(NodeType.Owner, Samples.NewId());
        await Storage.VisibilityOutbox.MarkAsync(settled, Samples.Now, Ct);
        await Storage.VisibilityOutbox.MarkAsync(settled, Samples.Now, Ct);
        await Storage.VisibilityOutbox.MarkAsync(pending, Samples.Now, Ct);
        await Storage.VisibilityOutbox.CompleteAsync(settled, (await Storage.VisibilityOutbox.GetAsync(settled, Ct))!.Version, Ct);

        // Act
        List<NodeRef> all = [];
        string? continuation = null;
        do
        {
            Page<NodeRef> page = await Storage.VisibilityOutbox.ListSubjectsAsync(2, continuation, Ct);
            page.Items.Count.ShouldBeLessThanOrEqualTo(2);
            all.AddRange(page.Items);
            continuation = page.ContinuationToken;
        }
        while (continuation is not null);

        // Assert
        all.Count(s => s == settled).ShouldBe(1);
        all.Count(s => s == pending).ShouldBe(1);
        all.Distinct().Count().ShouldBe(all.Count);
    }

    [Fact]
    public async Task GivenNoCheckpoint_WhenSavedTwiceFromTheSameRead_ThenTheSecondSaveFailsAndTheFirstPositionIsKept()
    {
        // Arrange
        string job = "job-" + Samples.Unique();
        Versioned<string?>? none = await Storage.JobCheckpoints.GetAsync(job, Ct);

        // Act
        ConditionalWriteResult first = await Storage.JobCheckpoints.SaveAsync(job, "page-2", null, Ct);
        ConditionalWriteResult second = await Storage.JobCheckpoints.SaveAsync(job, "page-9", null, Ct);

        // Assert
        none.ShouldBeNull();
        first.Status.ShouldBe(ConditionalWriteStatus.Updated);
        second.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        (await Storage.JobCheckpoints.GetAsync(job, Ct))!.Value.ShouldBe("page-2");
    }

    [Fact]
    public async Task GivenCheckpoint_WhenSavedWithItsTokenThenWithAStaleOne_ThenOnlyTheFirstSaveLandsAndNullRestartsTheWalk()
    {
        // Arrange
        string job = "job-" + Samples.Unique();
        VersionToken token = (await Storage.JobCheckpoints.SaveAsync(job, "page-2", null, Ct)).Version!.Value;

        // Act
        ConditionalWriteResult advanced = await Storage.JobCheckpoints.SaveAsync(job, null, token, Ct);
        ConditionalWriteResult stale = await Storage.JobCheckpoints.SaveAsync(job, "page-3", token, Ct);

        // Assert
        advanced.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        Versioned<string?> saved = (await Storage.JobCheckpoints.GetAsync(job, Ct))!;
        saved.Value.ShouldBeNull();
        saved.Version.ShouldBe(advanced.Version!.Value);
    }
}
