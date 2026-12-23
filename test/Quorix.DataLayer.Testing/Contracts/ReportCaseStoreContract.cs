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
    public async Task GivenAnOpenCase_WhenAnotherIsOpenedForItsTarget_ThenTheFirstStaysAndTheTargetIsListedOnce()
    {
        NodeRef target = Target();
        ReportCase first = new(Samples.NewId(), target, Samples.Now);

        WriteOutcome created = await Storage.ReportCases.TryOpenAsync(first, Ct);
        WriteOutcome replay = await Storage.ReportCases.TryOpenAsync(first, Ct);
        WriteOutcome other = await Storage.ReportCases.TryOpenAsync(new ReportCase(Samples.NewId(), target, Samples.Now.AddHours(1)), Ct);

        (created, replay, other).ShouldBe((WriteOutcome.Created, WriteOutcome.AlreadyExists, WriteOutcome.AlreadyExists));
        (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldBe(first);
        (await Equivalence.ReadAllAsync(t => Storage.ReportCases.ListOpenAsync(500, t, Ct))).Count(c => c.Target == target).ShouldBe(1);
        (await Storage.ReportCases.GetOpenAsync(Target(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenManyConcurrentOpensForOneTarget_WhenTheyRace_ThenExactlyOneCreatesTheCase()
    {
        NodeRef target = Target();

        WriteOutcome[] outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Storage.ReportCases.TryOpenAsync(new ReportCase(Samples.NewId(), target, Samples.Now), Ct), Ct)));

        outcomes.Count(o => o == WriteOutcome.Created).ShouldBe(1);
        outcomes.Count(o => o == WriteOutcome.AlreadyExists).ShouldBe(outcomes.Length - 1);
    }

    [Fact]
    public async Task GivenOpenCases_WhenReadInSmallPages_ThenEachComesOnceInTargetOrder()
    {
        ReportCase[] opened = [.. Enumerable.Range(0, 5).Select(_ => new ReportCase(Samples.NewId(), Target(), Samples.Now))];
        foreach (ReportCase reportCase in opened)
        {
            await Storage.ReportCases.TryOpenAsync(reportCase, Ct);
        }

        List<ReportCase> listed = await Equivalence.ReadAllAsync(t => Storage.ReportCases.ListOpenAsync(2, t, Ct));

        listed.Where(opened.Contains).ShouldBe(opened.OrderBy(c => c.Target.ToString(), StringComparer.Ordinal));
        listed.Select(c => c.Target.ToString()).ShouldBe(listed.Select(c => c.Target.ToString()).Order(StringComparer.Ordinal));
        await Should.ThrowAsync<ArgumentException>(() => Storage.ReportCases.ListOpenAsync(1, "not-a-token", Ct));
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
    }

    [Fact]
    public async Task GivenSeveralDecisionsAboutATarget_WhenTheLatestIsAsked_ThenItIsTheNewestTime()
    {
        NodeRef target = Target();
        (await Storage.ReportCases.LastDecidedAtAsync(target, Ct)).ShouldBeNull();
        await Storage.ReportCases.DecideAsync(Decision(Samples.NewId(), target, ReportOutcome.Warned, Samples.Now.AddHours(2)), Ct);
        await Storage.ReportCases.DecideAsync(Decision(Samples.NewId(), target, ReportOutcome.Warned, Samples.Now), Ct);
        await Storage.ReportCases.TryOpenAsync(new ReportCase(Samples.NewId(), target, Samples.Now.AddHours(5)), Ct);

        (await Storage.ReportCases.LastDecidedAtAsync(target, Ct)).ShouldBe(Samples.Now.AddHours(2));
    }

    [Fact]
    public async Task GivenAnOpenCase_WhenItIsClosed_ThenOnlyTheNamedCaseGoesAndClosingAgainChangesNothing()
    {
        NodeRef target = Target();
        ReportCase first = new(Samples.NewId(), target, Samples.Now);
        await Storage.ReportCases.TryOpenAsync(first, Ct);

        await Storage.ReportCases.CloseAsync(target, Samples.NewId(), Ct);
        ReportCase? afterWrongId = await Storage.ReportCases.GetOpenAsync(target, Ct);
        await Storage.ReportCases.CloseAsync(target, first.Id, Ct);
        await Storage.ReportCases.CloseAsync(target, first.Id, Ct);
        ReportCase next = new(Samples.NewId(), target, Samples.Now.AddDays(1));
        WriteOutcome reopened = await Storage.ReportCases.TryOpenAsync(next, Ct);
        await Storage.ReportCases.CloseAsync(target, first.Id, Ct);

        afterWrongId.ShouldBe(first);
        reopened.ShouldBe(WriteOutcome.Created);
        (await Storage.ReportCases.GetOpenAsync(target, Ct)).ShouldBe(next, "a late close of the earlier case must not remove the newer one");
    }

    [Fact]
    public async Task GivenReportsOnSeveralTargets_WhenEveryReportIsScanned_ThenEachComesBackOnce()
    {
        NodeRef target = Target();
        ContentReport[] filed =
        [
            new(Samples.NewId(), target, Samples.NewId(), Samples.NewId(), ReportReason.Spam, null, Samples.Now),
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
        string foreign = (await Storage.Reports.ListAsync(target, 1, null, Ct)).ContinuationToken.ShouldNotBeNull();
        await Should.ThrowAsync<ArgumentException>(() => Storage.Reports.ListAllAsync(1, foreign, Ct));
    }

    private static NodeRef Target() => new(NodeType.Thesis, Samples.NewId());

    private static ReportDecision Decision(QxId caseId, NodeRef target, ReportOutcome outcome, DateTimeOffset at) =>
        new(caseId, target, outcome, "spam", Samples.NewId(), at, "2026-01", Samples.NewId(), Samples.NewId(), outcome == ReportOutcome.Removed ? Samples.NewId() : null);
}
