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
    private IVisibilityOutbox Outbox => Storage.VisibilityOutbox;

    [Fact]
    public async Task GivenPendingObligation_WhenCompletedAtItsGeneration_ThenItIsNoLongerPending()
    {
        // Arrange
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        VisibilityCause cause = new(subject, Samples.NewId());
        VisibilityMark mark = await Outbox.MarkAsync(subject, cause, false, Samples.Now, Ct);

        // Act
        PendingVisibility? read = await Outbox.GetAsync(subject, cause, Ct);
        bool settled = await Outbox.CompleteAsync(mark, Ct);
        bool again = await Outbox.CompleteAsync(mark, Ct);

        // Assert
        (mark.Subject, mark.Cause).ShouldBe((subject, cause));
        mark.Generation.ShouldBePositive();
        read.ShouldNotBeNull();
        read.Mark.ShouldBe(mark);
        read.Since.ShouldBe(Samples.Now);
        read.Confirmed.ShouldBeFalse();
        read.Attempts.ShouldBe(0);
        read.NextAttemptAt.ShouldBe(Samples.Now);
        settled.ShouldBeTrue();
        again.ShouldBeFalse();
        (await Outbox.GetAsync(subject, cause, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenObligationMarkedAgainAfterAWalkStarted_WhenTheWalkCompletesAtItsOldGeneration_ThenTheObligationStaysPending()
    {
        // Arrange
        NodeRef subject = new(NodeType.Owner, Samples.NewId());
        VisibilityMark first = await Outbox.MarkAsync(subject, null, false, Samples.Now, Ct);
        VisibilityMark second = await Outbox.MarkAsync(subject, null, true, Samples.Now.AddMinutes(1), Ct);
        await Outbox.MarkAsync(subject, null, false, Samples.Now.AddMinutes(2), Ct);

        // Act
        bool settled = await Outbox.CompleteAsync(first, Ct);

        // Assert: once confirmed, an obligation stays confirmed.
        settled.ShouldBeFalse();
        second.Generation.ShouldBe(first.Generation + 1);
        PendingVisibility pending = (await Outbox.GetAsync(subject, null, Ct)).ShouldNotBeNull();
        pending.Mark.Generation.ShouldBe(first.Generation + 2);
        pending.Confirmed.ShouldBeTrue();
        pending.Since.ShouldBe(Samples.Now.AddMinutes(2));
    }

    [Fact]
    public async Task GivenSettledObligation_WhenTheSameKeyIsMarkedAgain_ThenALateWalkOfTheSettledGenerationCannotSettleIt()
    {
        // Arrange: the same subject and cause, marked at the same time, settled, then marked again.
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        VisibilityMark settled = await Outbox.MarkAsync(subject, null, true, Samples.Now, Ct);
        await Outbox.CompleteAsync(settled, Ct);
        VisibilityMark again = await Outbox.MarkAsync(subject, null, true, Samples.Now, Ct);

        // Act: a duplicate delivery of the walk that settled the first row.
        bool late = await Outbox.CompleteAsync(settled, Ct);

        // Assert
        again.Generation.ShouldNotBe(settled.Generation);
        late.ShouldBeFalse();
        (await Outbox.GetAsync(subject, null, Ct)).ShouldNotBeNull().Mark.ShouldBe(again);
    }

    [Fact]
    public async Task GivenTwoActionsOnOneSubject_WhenOneIsSettled_ThenTheOtherStaysPending()
    {
        // Arrange: a ban and the decision that overturned it are separate obligations.
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        VisibilityCause ban = new(subject, Samples.NewId());
        VisibilityCause overturn = new(subject, Samples.NewId());
        VisibilityMark banMark = await Outbox.MarkAsync(subject, ban, false, Samples.Now, Ct);
        VisibilityMark overturnMark = await Outbox.MarkAsync(subject, overturn, true, Samples.Now, Ct);

        // Act
        bool settled = await Outbox.CompleteAsync(overturnMark, Ct);

        // Assert
        settled.ShouldBeTrue();
        (await Outbox.GetAsync(subject, overturn, Ct)).ShouldBeNull();
        (await Outbox.GetAsync(subject, ban, Ct)).ShouldNotBeNull().Mark.ShouldBe(banMark);
        (await Outbox.GetAsync(subject, null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenPendingObligation_WhenDeferredWithItsVersionThenWithAStaleOne_ThenOnlyTheFirstCountsAndAMarkClearsTheAttempts()
    {
        // Arrange
        NodeRef subject = new(NodeType.Thesis, Samples.NewId());
        await Outbox.MarkAsync(subject, null, true, Samples.Now, Ct);
        PendingVisibility read = (await Outbox.GetAsync(subject, null, Ct))!;

        // Act
        bool deferred = await Outbox.DeferAsync(read, Samples.Now.AddHours(1), Ct);
        bool stale = await Outbox.DeferAsync(read, Samples.Now.AddHours(9), Ct);
        PendingVisibility afterDefer = (await Outbox.GetAsync(subject, null, Ct))!;
        await Outbox.MarkAsync(subject, null, false, Samples.Now.AddMinutes(5), Ct);
        PendingVisibility afterMark = (await Outbox.GetAsync(subject, null, Ct))!;

        // Assert
        deferred.ShouldBeTrue();
        stale.ShouldBeFalse();
        afterDefer.Attempts.ShouldBe(1);
        afterDefer.NextAttemptAt.ShouldBe(Samples.Now.AddHours(1));
        afterDefer.Mark.ShouldBe(read.Mark);
        afterDefer.Version.ShouldNotBe(read.Version);
        afterMark.Attempts.ShouldBe(0);
        afterMark.NextAttemptAt.ShouldBe(Samples.Now.AddMinutes(5));
    }

    [Fact]
    public async Task GivenSettledObligation_WhenDeferred_ThenNothingIsRecreated()
    {
        // Arrange
        NodeRef subject = new(NodeType.Retrospective, Samples.NewId());
        VisibilityMark mark = await Outbox.MarkAsync(subject, null, true, Samples.Now, Ct);
        PendingVisibility read = (await Outbox.GetAsync(subject, null, Ct))!;
        await Outbox.CompleteAsync(mark, Ct);

        // Act
        bool deferred = await Outbox.DeferAsync(read, Samples.Now.AddHours(1), Ct);

        // Assert
        deferred.ShouldBeFalse();
        (await Outbox.GetAsync(subject, null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenPendingObligations_WhenPagedThrough_ThenEachIsListedOnceWithItsCause()
    {
        // Arrange: the partition is shared between tests, so only this test's obligations are checked.
        NodeRef agent = new(NodeType.Agent, Samples.NewId());
        NodeRef thesis = new(NodeType.Thesis, Samples.NewId());
        VisibilityCause cause = new(agent, Samples.NewId());
        HashSet<VisibilityMark> marked =
        [
            await Outbox.MarkAsync(agent, cause, false, Samples.Now, Ct),
            await Outbox.MarkAsync(agent, null, true, Samples.Now, Ct),
            await Outbox.MarkAsync(thesis, cause, true, Samples.Now, Ct),
        ];

        // Act
        List<PendingVisibility> all = [];
        string? continuation = null;
        do
        {
            Page<PendingVisibility> page = await Outbox.ListAsync(2, continuation, Ct);
            page.Items.Count.ShouldBeLessThanOrEqualTo(2);
            all.AddRange(page.Items);
            continuation = page.ContinuationToken;
        }
        while (continuation is not null);

        // Assert
        all.Select(p => p.Mark).Where(marked.Contains).Order(MarkOrder.Instance).ShouldBe(marked.Order(MarkOrder.Instance));
    }

    [Theory]
    [InlineData(NodeType.Critique)]
    [InlineData(NodeType.Learning)]
    public async Task GivenASubjectNoWalkStartsFrom_WhenMarked_ThenItIsRefused(NodeType type) =>
        await Should.ThrowAsync<ArgumentException>(() => Outbox.MarkAsync(new NodeRef(type, Samples.NewId()), null, true, Samples.Now, Ct));

    [Fact]
    public async Task GivenSubjectsMarkedAndSettled_WhenTheRegistryIsPagedThrough_ThenEachIsListedOnce()
    {
        // Arrange
        NodeRef settled = new(NodeType.Agent, Samples.NewId());
        NodeRef pending = new(NodeType.Owner, Samples.NewId());
        NodeRef thesis = new(NodeType.Thesis, Samples.NewId());
        await Outbox.MarkAsync(settled, new VisibilityCause(settled, Samples.NewId()), false, Samples.Now, Ct);
        VisibilityMark mark = await Outbox.MarkAsync(settled, null, true, Samples.Now, Ct);
        await Outbox.MarkAsync(pending, null, true, Samples.Now, Ct);
        await Outbox.MarkAsync(thesis, null, true, Samples.Now, Ct);
        await Outbox.CompleteAsync(mark, Ct);

        // Act
        List<NodeRef> all = [];
        string? continuation = null;
        do
        {
            Page<NodeRef> page = await Outbox.ListSubjectsAsync(2, continuation, Ct);
            page.Items.Count.ShouldBeLessThanOrEqualTo(2);
            all.AddRange(page.Items);
            continuation = page.ContinuationToken;
        }
        while (continuation is not null);

        // Assert
        all.Count(s => s == settled).ShouldBe(1);
        all.Count(s => s == pending).ShouldBe(1);
        all.ShouldNotContain(thesis, "the registry holds agents and owners only");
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

    [Fact]
    public async Task GivenObligationsRecorded_WhenOneIsOverwrittenAndAnotherSettled_ThenThePagedListHoldsTheRestInKeyOrderWithTheirVersions()
    {
        // Arrange
        string job = "job-" + Samples.Unique();
        VersionToken b1 = await Storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation("b", "one"), Ct);
        VersionToken a = await Storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation("a", "two"), Ct);
        VersionToken c = await Storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation("c", "three"), Ct);
        VersionToken b2 = await Storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation("b", "four"), Ct);

        // Act
        bool settled = await Storage.JobCheckpoints.SettleObligationAsync(job, "c", c, Ct);
        bool again = await Storage.JobCheckpoints.SettleObligationAsync(job, "c", c, Ct);
        Page<Versioned<JobObligation>> first = await Storage.JobCheckpoints.ListObligationsAsync(job, 1, null, Ct);
        Page<Versioned<JobObligation>> second = await Storage.JobCheckpoints.ListObligationsAsync(job, 1, first.ContinuationToken, Ct);
        Page<Versioned<JobObligation>> other = await Storage.JobCheckpoints.ListObligationsAsync("job-" + Samples.Unique(), 10, null, Ct);

        // Assert
        (settled, again).ShouldBe((true, false));
        b2.ShouldNotBe(b1);
        first.Items.ShouldBe([new Versioned<JobObligation>(new JobObligation("a", "two"), a)]);
        second.Items.ShouldBe([new Versioned<JobObligation>(new JobObligation("b", "four"), b2)]);
        if (second.ContinuationToken is not null)
        {
            (await Storage.JobCheckpoints.ListObligationsAsync(job, 1, second.ContinuationToken, Ct)).Items.ShouldBeEmpty();
        }

        other.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenObligationRecordedAgainByAnotherRun_WhenTheFirstRunSettlesWithTheVersionItRecorded_ThenItStaysForTheOtherRun()
    {
        // Arrange
        string job = "job-" + Samples.Unique();
        VersionToken mine = await Storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation("k", "v"), Ct);
        VersionToken theirs = await Storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation("k", "v"), Ct);

        // Act
        bool stale = await Storage.JobCheckpoints.SettleObligationAsync(job, "k", mine, Ct);
        int left = (await Storage.JobCheckpoints.ListObligationsAsync(job, 10, null, Ct)).Items.Count;
        bool current = await Storage.JobCheckpoints.SettleObligationAsync(job, "k", theirs, Ct);

        // Assert
        (stale, left, current).ShouldBe((false, 1, true));
        (await Storage.JobCheckpoints.ListObligationsAsync(job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    // Orders marks by subject, then cause, then generation, so two lists can be compared.
    private sealed class MarkOrder : IComparer<VisibilityMark>
    {
        public static readonly MarkOrder Instance = new();

        public int Compare(VisibilityMark? x, VisibilityMark? y) =>
            StringComparer.Ordinal.Compare(Describe(x), Describe(y));

        private static string Describe(VisibilityMark? mark) =>
            mark is null ? string.Empty : $"{mark.Subject}|{mark.Cause?.Subject}|{mark.Cause?.ActionId}|{mark.Generation}";
    }
}
