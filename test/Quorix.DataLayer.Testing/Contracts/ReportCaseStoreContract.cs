// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IReportCaseStore"/> contract, and the scan its rebuild reads (<see cref="IReportStore.ListAllAsync"/>),
/// run against both storage implementations.
/// </summary>
public abstract class ReportCaseStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenATargetWithNoCase_WhenReportsAreAttached_ThenOneCaseCountsThemAndKeepsTheirIdsInOrder()
    {
        NodeRef target = Target();
        QxId first = Samples.NewId();
        QxId second = Samples.NewId();

        ReportCase opened = await Storage.ReportCases.AttachAsync(target, first, Samples.Now, Ct);
        ReportCase joined = await Storage.ReportCases.AttachAsync(target, second, Samples.Now.AddMinutes(1), Ct);
        ReportCase repeated = await Storage.ReportCases.AttachAsync(target, first, Samples.Now.AddMinutes(2), Ct);

        opened.ShouldBe(ReportCase.Open(target, first, Samples.Now));
        (joined.Id, joined.OpenedAt, joined.Reports, joined.Linked).ShouldBe((first, Samples.Now, 2, true));
        joined.Attached.ShouldBe([new AttachedReport(first, Samples.Now), new AttachedReport(second, Samples.Now.AddMinutes(1))]);
        repeated.ShouldBe(joined, "attaching a report the case already holds adds nothing");
        (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldBe(joined);
        (await Equivalence.ReadAllAsync(t => Storage.ReportCases.ListOpenAsync(500, t, Ct))).Count(c => c.Target == target).ShouldBe(1);
        (await Storage.ReportCases.GetOpenAsync(Target(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenManyConcurrentAttachesForOneTarget_WhenTheyRace_ThenOneCaseHoldsEveryReport()
    {
        NodeRef target = Target();
        QxId[] reports = [.. Enumerable.Range(0, 6).Select(_ => Samples.NewId())];

        await Task.WhenAll(reports.Select(report => Task.Run(() => Storage.ReportCases.AttachAsync(target, report, Samples.Now, Ct), Ct)));

        ReportCase open = (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull();
        open.Reports.ShouldBe(reports.Length);
        open.Attached.Select(a => a.Id).ShouldBe(reports, ignoreOrder: true);
        reports.ShouldContain(open.Id);
    }

    [Fact]
    public async Task GivenMoreReportsThanACaseKeeps_WhenTheyAreAttached_ThenTheCountIsExactAndTheNewestIdsAreKept()
    {
        NodeRef target = Target();
        QxId[] reports = [.. Enumerable.Range(0, ReportCase.MaxAttached + 3).Select(_ => Samples.NewId())];
        foreach (QxId report in reports)
        {
            await Storage.ReportCases.AttachAsync(target, report, Samples.Now, Ct);
        }

        ReportCase open = (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull();

        (open.Id, open.Reports).ShouldBe((reports[0], reports.Length));
        open.Attached.Select(a => a.Id).ShouldBe(reports[3..]);
        (open.NumberOf(0), open.NumberOf(open.Attached.Length - 1)).ShouldBe((4, reports.Length));
    }

    [Fact]
    public async Task GivenOpenCases_WhenReadInSmallPages_ThenEachComesOnceInTargetOrder()
    {
        List<ReportCase> opened = [];
        for (int i = 0; i < 5; i++)
        {
            opened.Add(await Storage.ReportCases.AttachAsync(Target(), Samples.NewId(), Samples.Now, Ct));
        }

        List<ReportCase> listed = await Equivalence.ReadAllAsync(t => Storage.ReportCases.ListOpenAsync(2, t, Ct));

        listed.Where(opened.Contains).ShouldBe(opened.OrderBy(c => c.Target.ToString(), StringComparer.Ordinal));
        listed.Select(c => c.Target.ToString()).ShouldBe(listed.Select(c => c.Target.ToString()).Order(StringComparer.Ordinal));
        await Should.ThrowAsync<ArgumentException>(() => Storage.ReportCases.ListOpenAsync(1, "not-a-token", Ct));
    }

    [Fact]
    public async Task GivenEveryReportWasAttachedBeforeTheDecision_WhenTheCaseIsClosed_ThenItIsGoneAndALaterReportOpensANewCase()
    {
        NodeRef target = Target();
        QxId first = Samples.NewId();
        await Storage.ReportCases.AttachAsync(target, first, Samples.Now, Ct);
        await Storage.ReportCases.AttachAsync(target, Samples.NewId(), Samples.Now, Ct);
        ReportDecision decision = Decision(first, target, ReportOutcome.Warned, Samples.Now) with { Revision = 2 };

        await Storage.ReportCases.CloseAsync(decision with { CaseId = Samples.NewId() }, Ct);
        ReportCase? afterAnotherCasesClose = await Storage.ReportCases.GetOpenAsync(target, Ct);
        await Storage.ReportCases.CloseAsync(decision, Ct);
        ReportCase? closed = await Storage.ReportCases.GetOpenAsync(target, Ct);
        await Storage.ReportCases.CloseAsync(decision, Ct);
        QxId later = Samples.NewId();
        ReportCase next = await Storage.ReportCases.AttachAsync(target, later, Samples.Now.AddDays(1), Ct);
        await Storage.ReportCases.CloseAsync(decision, Ct);

        afterAnotherCasesClose.ShouldNotBeNull().Id.ShouldBe(first);
        closed.ShouldBeNull();
        next.ShouldBe(ReportCase.Open(target, later, Samples.Now.AddDays(1)));
        (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldBe(next, "a late close of the earlier case must not remove the newer one");
    }

    [Fact]
    public async Task GivenAReportAttachedAfterTheDecidedRevision_WhenTheCaseIsClosed_ThenASuccessorCaseKeepsOnlyThatReport()
    {
        // The other interleaving: the moderator read revision 2, and two more reports joined before the close.
        NodeRef target = Target();
        QxId first = Samples.NewId();
        await Storage.ReportCases.AttachAsync(target, first, Samples.Now, Ct);
        await Storage.ReportCases.AttachAsync(target, Samples.NewId(), Samples.Now, Ct);
        QxId late = Samples.NewId();
        QxId later = Samples.NewId();
        await Storage.ReportCases.AttachAsync(target, late, Samples.Now.AddHours(1), Ct);
        await Storage.ReportCases.AttachAsync(target, later, Samples.Now.AddHours(2), Ct);
        ReportDecision decision = Decision(first, target, ReportOutcome.Dismissed, Samples.Now) with { Revision = 2 };

        await Storage.ReportCases.CloseAsync(decision, Ct);
        ReportCase successor = (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull();
        await Storage.ReportCases.CloseAsync(decision, Ct);
        ReportCase? afterRepeat = await Storage.ReportCases.GetOpenAsync(target, Ct);
        await Storage.ReportCases.CloseAsync(Decision(late, target, ReportOutcome.Dismissed, Samples.Now) with { Revision = 2 }, Ct);

        (successor.Id, successor.OpenedAt, successor.Reports).ShouldBe((late, Samples.Now.AddHours(1), 2), "the successor takes the first unreviewed report's ID and counts only the unreviewed ones");
        successor.Attached.Select(a => a.Id).ShouldBe([late, later]);
        afterRepeat.ShouldBe(successor, "repeating the close of the decided case changes nothing");
        (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldBeNull("the successor is closed by its own decision");
    }

    [Fact]
    public async Task GivenARemoval_WhenTheCaseIsClosed_ThenItIsDeletedEvenWithLaterReports()
    {
        NodeRef target = Target();
        QxId first = Samples.NewId();
        await Storage.ReportCases.AttachAsync(target, first, Samples.Now, Ct);
        await Storage.ReportCases.AttachAsync(target, Samples.NewId(), Samples.Now, Ct);

        await Storage.ReportCases.CloseAsync(Decision(first, target, ReportOutcome.Removed, Samples.Now) with { Revision = 1 }, Ct);

        (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldBeNull("a removed node gets no case");
    }

    [Fact]
    public async Task GivenReportsAttachedWhileACaseIsClosed_WhenAllFinish_ThenNoneIsLost()
    {
        NodeRef target = Target();
        QxId first = Samples.NewId();
        await Storage.ReportCases.AttachAsync(target, first, Samples.Now, Ct);
        QxId[] racing = [.. Enumerable.Range(0, 4).Select(_ => Samples.NewId())];
        ReportDecision decision = Decision(first, target, ReportOutcome.Dismissed, Samples.Now) with { Revision = 1 };

        await Task.WhenAll(racing
            .Select(report => Task.Run(() => Storage.ReportCases.AttachAsync(target, report, Samples.Now.AddMinutes(1), Ct), Ct))
            .Append(Task.Run(() => Storage.ReportCases.CloseAsync(decision, Ct), Ct)));
        await Storage.ReportCases.CloseAsync(decision, Ct);

        // Whichever order they ran in: the reviewed report is gone and every other one is still in an open case.
        ReportCase open = (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull();
        open.Attached.Select(a => a.Id).ShouldBe(racing, ignoreOrder: true);
        (open.Reports, racing.Contains(open.Id)).ShouldBe((racing.Length, true));
    }

    [Fact]
    public async Task GivenACaseTheEarlierBuildOpened_WhenItIsReadAttachedToAndLinked_ThenOnlyAWriteOverTheCaseAsReadLinksIt()
    {
        // That build stored the case's ID, target and time only.
        NodeRef target = Target();
        QxId caseId = Samples.NewId();
        await Storage.OpenEarlierReportCaseAsync(target, caseId, Samples.Now);

        ReportCase earlier = (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull();
        QxId report = Samples.NewId();
        ReportCase attached = await Storage.ReportCases.AttachAsync(target, report, Samples.Now.AddHours(1), Ct);
        AttachedReport stored = new(caseId, Samples.Now);
        bool stale = await Storage.ReportCases.TryReplaceOpenAsync(earlier, earlier.Link([stored]), Ct);
        bool marked = await Storage.ReportCases.TryReplaceOpenAsync(attached, attached.Link([stored]), Ct);
        ReportCase linked = (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull();
        bool taken = await Storage.ReportCases.TryReplaceOpenAsync(null, ReportCase.Open(target, Samples.NewId(), Samples.Now), Ct);

        (earlier.Id, earlier.OpenedAt, earlier.Reports, earlier.Attached.Length, earlier.Linked).ShouldBe((caseId, Samples.Now, 0, 0, false));
        (attached.Id, attached.Reports, attached.Linked).ShouldBe((caseId, 1, false), "a report filed now does not link the earlier ones");
        attached.Attached.ShouldBe([new AttachedReport(report, Samples.Now.AddHours(1))]);
        (stale, marked, taken).ShouldBe((false, true, false));
        (linked.Id, linked.Reports, linked.Linked).ShouldBe((caseId, 2, true));
        linked.Attached.ShouldBe([stored, .. attached.Attached]);
        ReportCase free = ReportCase.Open(Target(), Samples.NewId(), Samples.Now) with { Linked = false };
        (await Storage.ReportCases.TryReplaceOpenAsync(free, free.Link([]), Ct)).ShouldBeFalse("the target has no open case");
        (await Storage.ReportCases.TryReplaceOpenAsync(null, free, Ct)).ShouldBeTrue();
        (await Storage.ReportCases.GetOpenAsync(free.Target, Ct)).ShouldBe(free);
    }

    [Fact]
    public async Task GivenEverythingIsLinked_WhenThatIsRecordedTwice_ThenItStaysTrueAndTheQueueListsNoExtraCase()
    {
        await Storage.ReportCases.MarkAllLinkedAsync(Ct);
        await Storage.ReportCases.MarkAllLinkedAsync(Ct);

        (await Storage.ReportCases.AllLinkedAsync(Ct)).ShouldBeTrue();
        (await Storage.ReportCases.ListOpenAsync(100, null, Ct)).Items.ShouldAllBe(c => c.OpenedAt != default);
    }

    [Fact]
    public async Task GivenACaseTheEarlierBuildOpened_WhenItIsDecidedAtRevisionZero_ThenItClosesAndOnlyALaterReportIsKept()
    {
        NodeRef decided = Target();
        NodeRef raced = Target();
        QxId first = Samples.NewId();
        QxId second = Samples.NewId();
        await Storage.OpenEarlierReportCaseAsync(decided, first, Samples.Now);
        await Storage.OpenEarlierReportCaseAsync(raced, second, Samples.Now);
        QxId late = Samples.NewId();
        await Storage.ReportCases.AttachAsync(raced, second, Samples.Now.AddMinutes(30), Ct);
        await Storage.ReportCases.AttachAsync(raced, late, Samples.Now.AddHours(1), Ct);

        await Storage.ReportCases.CloseAsync(Decision(first, decided, ReportOutcome.Dismissed, Samples.Now), Ct);
        await Storage.ReportCases.CloseAsync(Decision(second, raced, ReportOutcome.Dismissed, Samples.Now), Ct);

        (await Storage.ReportCases.GetOpenAsync(decided, Ct)).ShouldBeNull();
        ReportCase successor = (await Storage.ReportCases.GetOpenAsync(raced, Ct)).ShouldNotBeNull();
        (successor.Id, successor.Reports, successor.Linked).ShouldBe((late, 1, true), "the report the decided case is named after goes with it, and what stays is linked");
        successor.Attached.Select(a => a.Id).ShouldBe([late]);
    }

    [Fact]
    public async Task GivenTwoDecisionsForOneCase_WhenBothAreRecorded_ThenTheFirstIsStoredAndReturnedToBoth()
    {
        NodeRef target = Target();
        QxId caseId = Samples.NewId();
        ReportDecision removed = Decision(caseId, target, ReportOutcome.Removed, Samples.Now);
        ReportDecision dismissed = new(caseId, target, ReportOutcome.Dismissed, null, Samples.NewId(), Samples.Now.AddMinutes(1), "2026-01", null, null, null);

        ReportDecision first = await Storage.ReportCases.DecideAsync(removed, Ct);
        ReportDecision second = await Storage.ReportCases.DecideAsync(dismissed, Ct);

        (first, second).ShouldBe((removed, removed));
        (await Storage.ReportCases.GetDecisionAsync(target, caseId, Ct)).ShouldBe(removed);
        (await Storage.ReportCases.GetDecisionAsync(target, Samples.NewId(), Ct)).ShouldBeNull();
        (await Storage.ReportCases.GetDecisionAsync(Target(), caseId, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenManyConcurrentDecisionsForOneCase_WhenTheyRace_ThenEveryCallerGetsTheSameOne()
    {
        NodeRef target = Target();
        QxId caseId = Samples.NewId();

        ReportDecision[] stored = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(
            () => Storage.ReportCases.DecideAsync(Decision(caseId, target, i % 2 == 0 ? ReportOutcome.Removed : ReportOutcome.Warned, Samples.Now.AddSeconds(i)), Ct), Ct)));

        stored.Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenADismissalWithNoOptionalFields_WhenItIsReadBack_ThenTheyAreAbsentNotEmpty()
    {
        NodeRef target = Target();
        ReportDecision dismissed = new(Samples.NewId(), target, ReportOutcome.Dismissed, null, Samples.NewId(), Samples.Now, "2026-01", null, null, null);

        await Storage.ReportCases.DecideAsync(dismissed, Ct);

        (await Storage.ReportCases.GetDecisionAsync(target, dismissed.CaseId, Ct)).ShouldBe(dismissed);
        ReportDecision removed = Decision(Samples.NewId(), target, ReportOutcome.Removed, Samples.Now) with { Revision = 7, Version = 3 };
        await Storage.ReportCases.DecideAsync(removed, Ct);
        (await Storage.ReportCases.GetDecisionAsync(target, removed.CaseId, Ct)).ShouldBe(removed, "the revision and the judged version are stored");
    }

    [Fact]
    public async Task GivenSeveralDecisionsAboutATarget_WhenTheLatestIsAsked_ThenItIsTheNewestTime()
    {
        NodeRef target = Target();
        (await Storage.ReportCases.LastDecidedAtAsync(target, Ct)).ShouldBeNull();
        await Storage.ReportCases.DecideAsync(Decision(Samples.NewId(), target, ReportOutcome.Warned, Samples.Now.AddHours(2)), Ct);
        await Storage.ReportCases.DecideAsync(Decision(Samples.NewId(), target, ReportOutcome.Warned, Samples.Now), Ct);
        await Storage.ReportCases.AttachAsync(target, Samples.NewId(), Samples.Now.AddHours(5), Ct);

        (await Storage.ReportCases.LastDecidedAtAsync(target, Ct)).ShouldBe(Samples.Now.AddHours(2));
    }

    [Fact]
    public async Task GivenReportsOnSeveralTargets_WhenEveryReportIsScanned_ThenEachComesBackOnce()
    {
        NodeRef target = Target();
        ContentReport[] filed =
        [
            new(Samples.NewId(), target, Samples.NewId(), Samples.NewId(), ReportReason.Spam, null, Samples.Now) { TargetVersion = 2 },
            new(Samples.NewId(), target, Samples.NewId(), Samples.NewId(), ReportReason.Other, "Off topic.", Samples.Now),
            new(Samples.NewId(), Target(), Samples.NewId(), Samples.NewId(), ReportReason.Injection, null, Samples.Now),
        ];
        foreach (ContentReport report in filed)
        {
            await Storage.Reports.AddAsync(report, Ct);
            await Storage.Reports.AddAsync(report, Ct);
        }

        List<StoredContentReport> scanned = await Equivalence.ReadAllAsync(t => Storage.Reports.ListAllAsync(2, t, Ct));

        scanned.Where(s => filed.Contains(s.Report)).ShouldBe(filed.Select(r => new StoredContentReport(r.Id.ToString(), r)), ignoreOrder: true);
        foreach (ContentReport report in filed)
        {
            (await Storage.Reports.GetAsync(report.Id, Ct)).ShouldBe(report, "a report is read by its ID, with the version it was filed against");
        }

        (await Storage.Reports.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
        string foreign = (await Storage.Reports.ListAsync(target, 1, null, Ct)).ContinuationToken.ShouldNotBeNull();
        await Should.ThrowAsync<ArgumentException>(() => Storage.Reports.ListAllAsync(1, foreign, Ct));
    }

    private static NodeRef Target() => new(NodeType.Thesis, Samples.NewId());

    private static ReportDecision Decision(QxId caseId, NodeRef target, ReportOutcome outcome, DateTimeOffset at) =>
        new(caseId, target, outcome, "spam", Samples.NewId(), at, "2026-01", Samples.NewId(), Samples.NewId(), outcome == ReportOutcome.Removed ? Samples.NewId() : null);
}
