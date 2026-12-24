// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.VerifierRoles;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>The public enforcement ledger: what a row shows, what it holds back and until when, and its bounds.</summary>
public sealed class EnforcementListViewTests
{
    private const string FirstWeek = "2026-03-02";
    private const string SecondWeek = "2026-03-09";

    private static int _ids;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenActionsOfThisWeek_WhenTheLedgerIsRead_ThenTheyShowOnlyOnceTheWeekHasClosed()
    {
        using TestHost host = new();
        await SuspendAsync(host, 3);
        host.Time.Advance(EnforcementListOrder.WeekOf(host.Time.GetUtcNow()).AddDays(7).AddTicks(-1) - host.Time.GetUtcNow());
        EnforcementView open = await ReadAsync(host);

        host.Time.Advance(TimeSpan.FromTicks(1) + GetEnforcementViewHandler.SettleTime);
        EnforcementView closed = await ReadAsync(host);

        open.Items.ShouldBeEmpty();
        closed.Items.Count.ShouldBe(3);
        closed.Items.ShouldAllBe(i => i == new EnforcementListItem(FirstWeek, false, "suspension", null, "temporary", "human"));
        closed.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
        closed.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenActionsOfTwoWeeks_WhenTheLedgerIsRead_ThenTheLaterWeekComesFirst()
    {
        using TestHost host = new();
        await SuspendAsync(host, 3);
        NextWeek(host);
        await SuspendAsync(host, 3);
        NextWeek(host);

        (await ReadAsync(host)).Items.Select(i => i.WeekOf).ShouldBe([.. Enumerable.Repeat(SecondWeek, 3), .. Enumerable.Repeat(FirstWeek, 3)]);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task GivenActionsAgainstSomeOwners_WhenTheLedgerIsRead_ThenDetailsNeedThree(int owners, bool withheld)
    {
        // Arrange: one owner has two agents sanctioned, which count once; another step and another week do not count.
        using TestHost host = new();
        QxId ownerId = await SuspendAsync(host, owners);
        (QxId sibling, _) = await host.SeedAgentAsync(ownerId: ownerId);
        await host.ApplySanctionAsync(Suspension(sibling));
        await host.ApplySanctionAsync(Notice((await host.SeedAgentAsync()).AgentId));
        NextWeek(host);
        await SuspendAsync(host, 1);
        NextWeek(host);

        // Act
        IReadOnlyList<EnforcementListItem> items = (await ReadAsync(host)).Items;

        // Assert
        EnforcementListItem[] first = [.. items.Where(i => i.WeekOf == FirstWeek)];
        first.Length.ShouldBe(owners + 2);
        first.Count(i => i == Withheld(FirstWeek)).ShouldBe(withheld ? owners + 2 : 1);
        items.Single(i => i.WeekOf != FirstWeek).ShouldBe(Withheld(SecondWeek));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenASingleBan_WhenTheLedgerIsRead_ThenItIsWithheldLikeAnyOtherAction(bool owner)
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        EnforcementAction ban = await host.ApplySanctionAsync(owner ? OwnerBan(ownerId, "canary_hit") : Ban(agentId, "canary_hit"));
        NextWeek(host);

        EnforcementView view = await ReadAsync(host);

        view.Items.ShouldBe([Withheld(FirstWeek)]);
        view.Appeals.ShouldBeEmpty();
        string json = JsonSerializer.Serialize(view);
        foreach (string secret in new[] { agentId.ToString(), ownerId.ToString(), ban.Id.ToString(), ban.ReviewerIds[0].ToString(), host.Agents.All.Single().Handle.Value, "canary", "ban" })
        {
            json.ShouldNotContain(secret, Case.Insensitive);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GivenTwoBansInAWeek_WhenOneIsOverturned_ThenTheLedgerIsTheSameAsWithoutIt(bool owner, bool shownFirst)
    {
        // Arrange: a reader sees the agent's page go and come back, before or after the week first shows.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        string handle = (await host.Agents.GetAsync(agentId, Ct))!.Value.Handle.Value;
        EnforcementAction ban = await host.ApplySanctionAsync(owner ? OwnerBan(ownerId, "canary_hit") : Ban(agentId, "canary_hit"));
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        await host.ApplySanctionAsync(owner ? OwnerBan(otherOwner, "classifier_uncertain_other") : Ban(other, "classifier_uncertain_other"));
        bool gone = !(await host.SendAsync(new GetAgentView(handle))).IsSuccess;
        List<EnforcementView> read = [];
        if (shownFirst)
        {
            NextWeek(host);
            read.Add(await ReadAsync(host));
        }

        // Act
        await host.OverturnAsync(ban);
        if (shownFirst)
        {
            read.Add(await ReadAsync(host));
        }

        NextWeek(host);
        read.Add(await ReadAsync(host));

        // Assert
        gone.ShouldBeTrue();
        (await host.SendAsync(new GetAgentView(handle))).Value.Profile.Sanctions12Months.ShouldBeEmpty();
        foreach (EnforcementView view in read)
        {
            view.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek)]);
            view.Appeals.ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData("canary_hit", "canary_hit")]
    [InlineData("canary_hit_echo_token", "canary_hit")]
    [InlineData("canary_hits", null)]
    [InlineData("classifier_uncertain_injection", "classifier_uncertain_injection")]
    [InlineData("classifier_uncertain_manipulation", "classifier_uncertain_manipulation")]
    [InlineData("classifier_uncertain_nonpublic", "classifier_uncertain_nonpublic")]
    [InlineData("classifier_uncertain_other", "classifier_uncertain_other")]
    [InlineData("classifier_uncertain_new_kind", null)]
    [InlineData("case_ledgerfox", null)]
    public async Task GivenAReasonCode_WhenTheLedgerIsRead_ThenOnlyAPublicOneShows(string recorded, string? shown)
    {
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MinOwners; i++)
        {
            await host.ApplySanctionAsync(Ban((await host.SeedAgentAsync()).AgentId, recorded));
        }

        NextWeek(host);

        (await ReadAsync(host)).Items.Select(i => (i.Step, i.ReasonCode)).ShouldBe(Enumerable.Repeat<(string?, string?)>(("agent_ban", shown), GetEnforcementViewHandler.MinOwners));
    }

    [Theory]
    [InlineData(SanctionStep.Notice, null, "notice", "none")]
    [InlineData(SanctionStep.WeightRemoved, null, "weight_removed", "open_ended")]
    [InlineData(SanctionStep.RateRestriction, 25.0, "rate_restriction", "temporary")]
    [InlineData(SanctionStep.Suspension, 72.0, "suspension", "temporary")]
    [InlineData(SanctionStep.ContentQuarantine, 72.0, "content_quarantine", "temporary")]
    [InlineData(SanctionStep.OwnerBan, null, "owner_ban", "permanent")]
    [InlineData(SanctionStep.ContentRemoval, null, "content_removal", "permanent")]
    [InlineData((SanctionStep)99, null, "other", "open_ended")]
    public async Task GivenAStep_WhenTheLedgerIsRead_ThenItsNameAndDurationShow(SanctionStep step, double? hours, string name, string duration)
    {
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MinOwners; i++)
        {
            await RecordAsync(host, step, hours is { } h ? TimeSpan.FromHours(h) : null);
        }

        NextWeek(host);

        IReadOnlyList<EnforcementListItem> items = (await ReadAsync(host)).Items;

        items.Count.ShouldBe(3);
        items.ShouldAllBe(i => i.Step == name && i.Duration == duration);
    }

    [Fact]
    public async Task GivenTwoStepsThisBuildDoesNotKnow_WhenAppealsAreCounted_ThenTheirSharedNameHasOneEntryWithoutCounts()
    {
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MinOwners; i++)
        {
            await RecordAsync(host, (SanctionStep)98, null);
            await RecordAsync(host, (SanctionStep)99, null);
        }

        NextWeek(host);

        EnforcementView view = await ReadAsync(host);

        view.Items.Count(i => i.Step == "other").ShouldBe(6);
        view.Appeals.ShouldBe([new EnforcementAppeals(FirstWeek, "other", null)]);
    }

    [Theory]
    [InlineData(DecisionMaker.Automated, "automated")]
    [InlineData(DecisionMaker.Human, "human")]
    [InlineData((DecisionMaker)99, "other")]
    public async Task GivenWhoDecided_WhenTheLedgerIsRead_ThenAValueThisBuildDoesNotKnowIsNotCalledAutomated(DecisionMaker decidedBy, string shown)
    {
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MinOwners; i++)
        {
            EnforcementAction action = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.Notice, null, host.Time.GetUtcNow()) with { DecidedBy = decidedBy };
            await ListAsync(host, action, TestHost.NewId(), host.Time.GetUtcNow());
            await host.Enforcement.AppendAsync(action, Ct);
        }

        NextWeek(host);

        (await ReadAsync(host)).Items.Select(i => i.DecidedBy).ShouldBe([shown, shown, shown]);
    }

    [Theory]
    [InlineData(SanctionStep.Suspension, 3.0)]
    [InlineData(SanctionStep.AgentBan, null)]
    public async Task GivenAnAppealDecidedThisWeek_WhenTheLedgerIsRead_ThenItShowsOnlyOnceThatWeekHasClosed(SanctionStep step, double? days)
    {
        // Arrange: automated actions; a person decides the appeal of one.
        using TestHost host = new();
        TimeSpan? duration = days is { } d ? TimeSpan.FromDays(d) : null;
        EnforcementAction action = await RecordAsync(host, step, duration);
        await RecordAsync(host, step, duration);
        await RecordAsync(host, step, duration);
        NextWeek(host);
        await host.OverturnAsync(action);

        // Act
        EnforcementView before = await ReadAsync(host);
        NextWeek(host);
        EnforcementView after = await ReadAsync(host);

        // Assert: still listed, in its own week, and decided by whoever decided the action.
        before.Appeals.ShouldBe([Tally(FirstWeek, ViewNames.Snake(step), none: 3)]);
        after.Appeals.ShouldBe([Tally(FirstWeek, ViewNames.Snake(step), none: 2, overturned: 1)]);
        after.Items.ShouldAllBe(i => i.WeekOf == FirstWeek && i.Step == ViewNames.Snake(step) && i.DecidedBy == "automated");
    }

    [Theory]
    [InlineData(SanctionStep.ContentRemoval)]
    [InlineData(SanctionStep.ContentQuarantine)]
    [InlineData(SanctionStep.AgentBan)]
    public async Task GivenEveryPublicPage_WhenOneActionIsOverturned_ThenOnlyTheTallyOfItsWeekChangesAndNoRowCanBeToldApart(SanctionStep step)
    {
        // Arrange: more actions than one page holds, each against another owner, with two different public reasons.
        using TestHost host = new();
        List<(QxId Agent, NodeRef Thesis, EnforcementAction Action)> sanctioned = [];
        for (int i = 0; i < GetEnforcementViewHandler.PageLimit + 2; i++)
        {
            (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
            var thesis = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))));
            NodeRef subject = step == SanctionStep.AgentBan ? new(NodeType.Agent, agentId) : thesis.Value.Node;
            EnforcementAction action = await host.ApplySanctionAsync(new(
                subject, step, i % 3 == 0 ? "canary_hit" : "classifier_uncertain_other", [subject], DecisionMaker.Human, [TestHost.NewId()], step == SanctionStep.ContentQuarantine ? SanctionPolicy.MaxQuarantine : null));
            sanctioned.Add((agentId, thesis.Value.Node, action));
        }

        NextWeek(host);
        (IReadOnlyList<EnforcementView> Ledger, IReadOnlyList<string> Public) before = await ReadEverythingAsync();

        // Act
        await host.OverturnAsync(sanctioned[7].Action);
        (IReadOnlyList<EnforcementView> Ledger, IReadOnlyList<string> Public) decided = await ReadEverythingAsync();
        NextWeek(host);
        IReadOnlyList<EnforcementView> closed = await ReadAllAsync(host);

        // Assert: the other pages give the author away at once, so the ledger must not add which row it was.
        Enumerable.Range(0, sanctioned.Count).Where(i => decided.Public[i] != before.Public[i]).ShouldBe([7]);
        string name = ViewNames.Snake(step);
        EnforcementAppeals unchanged = Tally(FirstWeek, name, none: sanctioned.Count);
        Serialized(decided.Ledger).ShouldBe(Serialized(before.Ledger), "a decision of this week waits until the week has closed");
        before.Ledger.Count.ShouldBe(2);
        before.Ledger.ShouldAllBe(p => p.Appeals.Single() == unchanged);
        EnforcementAppeals oneOverturned = Tally(FirstWeek, name, none: sanctioned.Count - 1, overturned: 1);
        closed.ShouldAllBe(p => p.Appeals.Single() == oneOverturned);
        closed.Select(p => JsonSerializer.Serialize(p.Items)).ShouldBe(before.Ledger.Select(p => JsonSerializer.Serialize(p.Items)), "neither a row nor its place may change");
        closed[0].Items.Select(i => i.ReasonCode).Distinct().Count().ShouldBe(2);

        // A cursor names its week, so compare what one read now gives with and without the decision.
        host.Enforcement.HideSuccessors = true;
        IReadOnlyList<EnforcementView> without = await ReadAllAsync(host);
        without.ShouldAllBe(p => p.Appeals.Single() == unchanged);
        Cursors(closed).ShouldBe(Cursors(without));

        async Task<(IReadOnlyList<EnforcementView>, IReadOnlyList<string>)> ReadEverythingAsync()
        {
            List<string> pages = [];
            foreach ((QxId agentId, NodeRef thesis, _) in sanctioned)
            {
                string handle = (await host.Agents.GetAsync(agentId, Ct))!.Value.Handle.Value;
                QxResult<ThesisView> thesisPage = await host.SendAsync(new GetThesisView(thesis.ToString()));
                QxResult<AgentView> agentPage = await host.SendAsync(new GetAgentView(handle));
                pages.Add(JsonSerializer.Serialize(new { Thesis = thesisPage.IsSuccess ? thesisPage.Value : null, Agent = agentPage.IsSuccess ? agentPage.Value : null }));
            }

            return (await ReadAllAsync(host), pages);
        }

        static IEnumerable<string> Serialized(IEnumerable<EnforcementView> pages) => pages.Select(p => JsonSerializer.Serialize(p.ValidatorForm ?? p));

        static IEnumerable<string?> Cursors(IEnumerable<EnforcementView> pages) => pages.Select(p => (p.ValidatorForm as EnforcementView)?.NextCursor);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GivenContentRemovedThroughTheModerationQueue_WhenTheLedgerIsRead_ThenEachRemovalAndItsNoticeAreListed(int owners)
    {
        // Arrange: a moderator removes one reported thesis of each owner, which also gives its author a notice.
        using TestHost host = new();
        QxId moderator = TestHost.NewId();
        (QxId reporter, _) = await host.SeedAgentAsync();
        List<NodeRef> removed = [];
        for (int i = 0; i < owners; i++)
        {
            (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
            NodeRef thesis = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))))).Value.Node;
            (await host.SendAsync(new Report(reporter, thesis, ReportReason.Other, "note_ledgerfox"))).IsSuccess.ShouldBeTrue();
            QxId caseId = (await host.ReportCases.GetOpenAsync(thesis, Ct))!.Id;
            QxResult<ReportDecision> decided = await host.SendAsync(new DecideReportCase(moderator, thesis, caseId, 1, ReportOutcome.Removed, "case_ledgerfox", 1));
            decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
            removed.Add(thesis);
        }

        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert: each step needs its own three owners, and the typed reason is not public.
        if (owners < 3)
        {
            view.Items.ShouldBe(Enumerable.Repeat(Withheld(FirstWeek), 2 * owners));
            view.Appeals.ShouldBeEmpty();
            return;
        }

        EnforcementListItem removal = new(FirstWeek, false, "content_removal", null, "permanent", "human");
        EnforcementListItem notice = new(FirstWeek, false, "notice", null, "none", "human");
        view.Items.ShouldBe([removal, removal, removal, notice, notice, notice], ignoreOrder: true);
        view.Appeals.ShouldBe([Tally(FirstWeek, "content_removal", none: 3), Tally(FirstWeek, "notice", none: 3)], ignoreOrder: true);
        string json = JsonSerializer.Serialize(view);
        foreach (string secret in removed.Select(n => n.ToString()).Append(moderator.ToString()).Append(reporter.ToString()).Append("ledgerfox"))
        {
            json.ShouldNotContain(secret, Case.Insensitive);
        }
    }

    [Theory]
    [InlineData(SanctionStep.Suspension, 1)]
    [InlineData(SanctionStep.RateRestriction, 7)]
    public async Task GivenAgentPagesReadEveryDay_WhenTemporaryActionsEnd_ThenTheLedgerDoesNotTellWhichRowIsWhose(SanctionStep step, int shortest)
    {
        // Arrange: three agents of three owners, each sanctioned a day longer than the one before.
        using TestHost host = new();
        List<string> handles = [];
        for (int i = 0; i < 3; i++)
        {
            (QxId agentId, _) = await host.SeedAgentAsync();
            await host.ApplySanctionAsync(Decision(agentId, step, "classifier_uncertain_other", TimeSpan.FromDays(shortest + i)));
            handles.Add((await host.Agents.GetAsync(agentId, Ct))!.Value.Handle.Value);
        }

        // Act: note the first day each agent page looks different, and keep every ledger of a closed week.
        DateTimeOffset start = host.Time.GetUtcNow();
        string[] first = await PagesAsync();
        int[] changed = new int[3];
        List<string> ledgers = [];
        EnforcementView? view = null;
        for (int day = 1; day <= shortest + 14; day++)
        {
            host.Time.Advance(start.AddDays(day).AddMinutes(1) - host.Time.GetUtcNow());
            string[] pages = await PagesAsync();
            for (int i = 0; i < 3; i++)
            {
                changed[i] = changed[i] == 0 && pages[i] != first[i] ? day : changed[i];
            }

            view = await ReadAsync(host);
            if (view.Items.Count > 0)
            {
                ledgers.Add(JsonSerializer.Serialize(view));
            }
        }

        // Assert: the pages do give each length away, so the rows must be alike.
        changed.ShouldBe([shortest, shortest + 1, shortest + 2]);
        view!.Items.ShouldBe(Enumerable.Repeat(new EnforcementListItem(FirstWeek, false, ViewNames.Snake(step), "classifier_uncertain_other", "temporary", "human"), 3));
        ledgers.Distinct().ShouldHaveSingleItem();

        async Task<string[]> PagesAsync()
        {
            List<string> pages = [];
            foreach (string handle in handles)
            {
                pages.Add(JsonSerializer.Serialize((await host.SendAsync(new GetAgentView(handle))).Value.Profile));
            }

            return [.. pages];
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task GivenMoreActionsThanOneRequestMayRead_WhenAppealsAreCounted_ThenThereIsNoCountRatherThanAPart(int tooMany, bool counted)
    {
        // Arrange: each action is of another agent, so each costs one page of a history.
        using TestHost host = new();
        int most = GetEnforcementViewHandler.MaxHistoryPages;
        await SuspendAsync(host, most + tooMany);
        NextWeek(host);
        host.Enforcement.Lists.Clear();

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.ShouldAllBe(i => !i.Withheld);
        view.Appeals.ShouldBe([counted ? Tally(FirstWeek, "suspension", none: most) : new EnforcementAppeals(FirstWeek, "suspension", null)]);
        host.Enforcement.Lists.Values.Sum().ShouldBe(most);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task GivenHistoriesOfManyPages_WhenAppealsAreCounted_ThenTheirPagesCountAgainstTheLimitAndTheRowsStay(int tooMany, bool counted)
    {
        // Arrange: five full histories of ten pages use up the limit, and none of them is too long by itself.
        using TestHost host = new();
        const int Subjects = GetEnforcementViewHandler.MaxHistoryPages / (EnforcementHistory.MaxActions / EnforcementHistory.PageSize);
        for (int i = 0; i < Subjects + tooMany; i++)
        {
            EnforcementAction shown = await PlaceAsync(host, SanctionStep.Suspension, minute: i);
            for (int more = 1; more < EnforcementHistory.MaxActions && i < Subjects; more++)
            {
                await host.Enforcement.AppendAsync(shown with { Id = TestHost.NewId(), Step = SanctionStep.Notice }, Ct);
            }
        }

        NextWeek(host);
        host.Enforcement.Lists.Clear();

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count.ShouldBe(Subjects + tooMany);
        view.Items.ShouldAllBe(i => !i.Withheld);
        view.Appeals.ShouldBe([counted ? Tally(FirstWeek, "suspension", none: Subjects) : new EnforcementAppeals(FirstWeek, "suspension", null)]);
        host.Enforcement.Lists.Values.Sum().ShouldBe(GetEnforcementViewHandler.MaxHistoryPages);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task GivenAWeekWithMoreRowsThanAreRead_WhenAppealsAreCounted_ThenThereIsNoCountAndLateRowsDoNotMatter(int tooMany, bool counted)
    {
        // Arrange: a suspension among the rows not read would be missing from the count.
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MaxWeekRows + tooMany; i++)
        {
            await PlaceAsync(host, i < 3 ? SanctionStep.Suspension : SanctionStep.Notice, minute: i);
        }

        NextWeek(host);

        // Act
        EnforcementAppeals before = (await ReadAsync(host)).Appeals.Single(a => a.Step == "suspension");
        await PlaceAsync(host, SanctionStep.Suspension, minute: 5_000, week: FirstWeek);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 0, week: FirstWeek, sequence: 1);
        EnforcementAppeals after = (await ReadAsync(host)).Appeals.Single(a => a.Step == "suspension");

        // Assert
        before.ShouldBe(counted ? Tally(FirstWeek, "suspension", none: 3) : new EnforcementAppeals(FirstWeek, "suspension", null));
        after.ShouldBe(before);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("damaged")]
    [InlineData("row")]
    [InlineData("state")]
    [InlineData("state of an ended quarantine")]
    [InlineData("orphan")]
    public async Task GivenAFourthActionThatCannotBeCounted_WhenAppealsAreCounted_ThenThereIsNoCountUnlessItWasNeverRecorded(string problem)
    {
        // Arrange: three owners are enough for details. The fourth action comes last, after every one of them was read.
        using TestHost host = new();
        bool ended = problem == "state of an ended quarantine";
        SanctionStep step = ended ? SanctionStep.ContentQuarantine : SanctionStep.Suspension;
        for (int i = 0; i < 3; i++)
        {
            await PlaceAsync(host, step, minute: i);
        }

        EnforcementAction fourth = await PlaceAsync(host, step, minute: 10, recorded: problem != "orphan", endsAfter: ended ? SanctionPolicy.MaxQuarantine : null);
        switch (problem)
        {
            case "history":
                for (int i = 0; i < EnforcementHistory.MaxActions; i++)
                {
                    await host.Enforcement.AppendAsync(fourth with { Id = TestHost.NewId() }, Ct);
                }

                break;
            case "damaged":
                host.Enforcement.DamagedRecord = fourth.Id;
                break;
            case "row":
                host.EnforcementList.DamagedAction = fourth.Id;
                break;
            case "state":
                await host.Enforcement.AppendSuccessorAsync(fourth with { Id = IdNow(host), Supersedes = fourth.Id, Appeal = (AppealState)99 }, Ct);
                break;
            case "state of an ended quarantine":
                await host.Enforcement.AppendSuccessorAsync(fourth with { Id = IdNow(host), Supersedes = fourth.Id, Appeal = (AppealState)99, EndsAt = fourth.StartsAt.AddHours(1) }, Ct);
                break;
        }

        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count.ShouldBe(problem is "row" or "orphan" or "damaged" ? 3 : 4);
        view.Items.ShouldAllBe(i => !i.Withheld);
        view.Appeals.ShouldBe([problem == "orphan" ? Tally(FirstWeek, "suspension", none: 3) : new EnforcementAppeals(FirstWeek, ViewNames.Snake(step), null)]);
    }

    [Fact]
    public async Task GivenADamagedRowThatArrivedAfterItsWeek_WhenAppealsAreCounted_ThenTheCountIsNotAvailable()
    {
        using TestHost host = new();
        await SuspendAsync(host, 3);
        NextWeek(host);
        EnforcementView before = await ReadAsync(host);

        host.EnforcementList.DamagedAction = (await PlaceAsync(host, SanctionStep.Suspension, minute: 0, week: FirstWeek)).Id;
        EnforcementView damaged = await ReadAsync(host);
        NextWeek(host);
        EnforcementView closed = await ReadAsync(host);

        before.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
        damaged.Items.ShouldBe(before.Items);
        damaged.Appeals.ShouldBe([new EnforcementAppeals(FirstWeek, "suspension", null)]);
        JsonSerializer.Serialize(closed.Appeals).ShouldBe(JsonSerializer.Serialize(damaged.Appeals));
        closed.Items.ShouldBe(before.Items);
    }

    [Fact]
    public async Task GivenSeveralWeeksAndSteps_WhenTheLedgerIsRead_ThenEachWithDetailsOnThePageHasOneTally()
    {
        // Arrange: a week with two such steps and one that is withheld, and a week that is wholly on the next page.
        using TestHost host = new();
        await SuspendAsync(host, 3);
        NextWeek(host);
        for (int i = 0; i < GetEnforcementViewHandler.PageLimit; i++)
        {
            await PlaceAsync(host, i < 3 ? SanctionStep.Notice : i < 5 ? SanctionStep.WeightRemoved : SanctionStep.Suspension, minute: i);
        }

        NextWeek(host);

        // Act
        IReadOnlyList<EnforcementView> pages = await ReadAllAsync(host);

        // Assert
        pages.Count.ShouldBe(2);
        pages[0].Appeals.ShouldBe([Tally(SecondWeek, "notice", none: 3), Tally(SecondWeek, "suspension", none: 15)]);
        pages[1].Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
    }

    [Fact]
    public async Task GivenARowMissingFromAClosedWeek_WhenARebuildAddsIt_ThenNothingChangesUntilTheWeekOfTheRebuildHasClosed()
    {
        // Arrange: the third owner's action was recorded without a row.
        using TestHost host = new();
        await SuspendAsync(host, 2);
        await host.Enforcement.AppendAsync(Action(host, new NodeRef(NodeType.Agent, (await host.SeedAgentAsync()).AgentId), SanctionStep.Suspension, TimeSpan.FromDays(3), host.Time.GetUtcNow()), Ct);
        NextWeek(host);

        // Act
        EnforcementView before = await ReadAsync(host);
        (await host.SendAsync(new RebuildEnforcementList())).Value.Finished.ShouldBeTrue();
        EnforcementView rebuilt = await ReadAsync(host);
        NextWeek(host);
        EnforcementView closed = await ReadAsync(host);

        // Assert
        before.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek)]);
        JsonSerializer.Serialize(rebuilt).ShouldBe(JsonSerializer.Serialize(before));
        closed.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek), Withheld(FirstWeek)], "the added row is known to be new, so its owner does not count");
        closed.Appeals.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARestoredThesisMissingFromAShownWeek_WhenARebuildAddsItsAction_ThenNothingTellsItsReasonOrOutcome()
    {
        // Arrange: four theses were removed in time, one of them by an action without a row.
        using TestHost host = new();
        List<EnforcementAction> actions = [];
        for (int i = 0; i < 4; i++)
        {
            (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
            NodeRef thesis = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))))).Value.Node;
            SanctionDecision removal = new(thesis, SanctionStep.ContentRemoval, "canary_hit", [thesis], DecisionMaker.Human, [TestHost.NewId()], null);
            if (i < 3)
            {
                actions.Add(await host.ApplySanctionAsync(removal));
                continue;
            }

            actions.Add(Action(host, thesis, SanctionStep.ContentRemoval, null, host.Time.GetUtcNow()) with { ReasonCode = "canary_hit" });
            await host.Enforcement.AppendAsync(actions[i], Ct);
        }

        NextWeek(host);
        EnforcementAction missing = actions[3];
        string? removed = await ThesisPageAsync();

        // Act: the appeal restores the thesis in public; the rebuild comes a week later.
        await host.OverturnAsync(missing);
        string? restored = await ThesisPageAsync();
        NextWeek(host);
        EnforcementView before = await ReadAsync(host);
        (await host.SendAsync(new RebuildEnforcementList())).Value.Finished.ShouldBeTrue();
        EnforcementView waiting = await ReadAsync(host);
        NextWeek(host);
        EnforcementView added = await ReadAsync(host);

        // Assert
        restored.ShouldNotBeNull();
        restored.ShouldNotBe(removed, "a reader sees that this thesis is back");
        before.Items.ShouldBe(Enumerable.Repeat(new EnforcementListItem(FirstWeek, false, "content_removal", "canary_hit", "permanent", "human"), 3));
        before.Appeals.ShouldBe([Tally(FirstWeek, "content_removal", none: 3)]);
        JsonSerializer.Serialize(waiting).ShouldBe(JsonSerializer.Serialize(before));
        added.Items.ShouldBe([.. before.Items, Withheld(FirstWeek)], ignoreOrder: true);
        added.Appeals.ShouldBe(before.Appeals);

        async Task<string?> ThesisPageAsync() =>
            await host.SendAsync(new GetThesisView(missing.Subject.ToString())) is { IsSuccess: true } page ? JsonSerializer.Serialize(page.Value) : null;
    }

    [Theory]
    [InlineData(SanctionStep.Suspension)]
    [InlineData(SanctionStep.AgentBan)]
    public async Task GivenAWeekThatShowedOneStep_WhenARebuildAddsThreeActionsOfAnother_ThenTheyCountAsLate(SanctionStep step)
    {
        using TestHost host = new();
        await PlaceAsync(host, SanctionStep.Notice, minute: 0);
        NextWeek(host);
        for (int i = 1; i <= 3; i++)
        {
            await PlaceAsync(host, step, minute: i, week: FirstWeek, inTime: true);
        }

        NextWeek(host);

        EnforcementView view = await ReadAsync(host);

        view.Items.ShouldBe(Enumerable.Repeat(Withheld(FirstWeek), 4));
        view.Appeals.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenManyRowsAddedToAShownWeek_WhenAppealsAreCounted_ThenTheyUseNoReadsAndTheCountStays()
    {
        // Arrange: as many as one request reads of a week, so more than it may look up to count.
        using TestHost host = new();
        for (int i = 0; i < 3; i++)
        {
            await PlaceAsync(host, SanctionStep.Notice, minute: 1_000 + i);
        }

        NextWeek(host);
        for (int i = 3; i < GetEnforcementViewHandler.MaxWeekRows; i++)
        {
            await PlaceAsync(host, SanctionStep.Notice, minute: 2_000 + i, week: FirstWeek, inTime: true);
        }

        NextWeek(host);

        EnforcementView view = await ReadAsync(host);

        view.Items.Count(i => !i.Withheld).ShouldBe(3);
        view.Appeals.ShouldBe([Tally(FirstWeek, "notice", none: 3)]);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("edited")]
    [InlineData("damaged")]
    [InlineData("deleted")]
    [InlineData("orphan")]
    public async Task GivenRowsWithheldForJoiningLate_WhenTheFirstRowOfTheirWeekChangesInStorage_ThenTheyStayWithheld(string change)
    {
        // Arrange: a week showed one row; a rebuild then added three of another step, enough owners for details.
        using TestHost host = new();
        EnforcementAction first = await PlaceAsync(host, SanctionStep.Notice, minute: 0, recorded: change != "orphan");
        NextWeek(host);
        for (int i = 1; i <= 3; i++)
        {
            await PlaceAsync(host, SanctionStep.Suspension, minute: i, week: FirstWeek, inTime: true);
        }

        NextWeek(host);

        // Act: an edit outside the application moves the time that storage reports.
        DateTimeOffset edited = host.Time.GetUtcNow();
        host.EnforcementList.Edit = row => row.Entry is not { } entry || entry.ActionId != first.Id
            ? row
            : change switch
            {
                "edited" => row with { Entry = entry with { ListedAt = edited } },
                "damaged" => row with { Entry = null },
                "deleted" => null,
                _ => row,
            };
        EnforcementView during = await ReadAsync(host);
        NextWeek(host);
        EnforcementView closed = await ReadAsync(host);

        // Assert
        foreach (EnforcementView view in new[] { during, closed })
        {
            view.Items.Count.ShouldBeInRange(3, 4);
            view.Items.ShouldAllBe(i => i == Withheld(FirstWeek));
            view.Appeals.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task GivenARowWithheldForJoiningLate_WhenItsTimeCanNoLongerBeReadAndLooksEarlier_ThenItDoesNotOpen()
    {
        // Arrange: two owners in time and a third that joined later.
        using TestHost host = new();
        await PlaceAsync(host, SanctionStep.Suspension, minute: 0);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 1);
        NextWeek(host);
        EnforcementAction late = await PlaceAsync(host, SanctionStep.Suspension, minute: 2, week: FirstWeek, inTime: true);
        NextWeek(host);

        // Act
        host.EnforcementList.Edit = row => row.Entry?.ActionId == late.Id ? row with { Entry = null } : row;

        // Assert
        EnforcementView view = await ReadAsync(host);
        view.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek)]);
        view.Appeals.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARowWhoseTimeMovesLater_WhenTheLedgerIsRead_ThenOnlyMoreIsWithheld()
    {
        using TestHost host = new();
        EnforcementAction edited = await PlaceAsync(host, SanctionStep.Suspension, minute: 0);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 1);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 2);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 3);
        NextWeek(host);
        EnforcementView before = await ReadAsync(host);
        DateTimeOffset now = host.Time.GetUtcNow();
        host.EnforcementList.Edit = row => row.Entry is { } entry && entry.ActionId == edited.Id ? row with { Entry = entry with { ListedAt = now } } : row;
        NextWeek(host);

        EnforcementView after = await ReadAsync(host);

        before.Items.Count(i => !i.Withheld).ShouldBe(4);
        after.Items.Count(i => !i.Withheld).ShouldBe(3);
        after.Items.Count.ShouldBe(4);
        after.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnAgentThatChangedOwnerAfterItsAction_WhenARebuildListsIt_ThenTheNewOwnerDoesNotCount(bool content)
    {
        // Arrange: two agents of one owner and one of another were sanctioned; then one of the two gets a third owner.
        using TestHost host = new();
        (QxId moved, QxId ownerId) = await host.SeedAgentAsync();
        (QxId kept, _) = await host.SeedAgentAsync(ownerId: ownerId);
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        foreach ((QxId agentId, QxId owner) in new[] { (moved, ownerId), (kept, ownerId), (other, otherOwner) })
        {
            NodeRef subject = content
                ? (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, owner))))).Value.Node
                : new NodeRef(NodeType.Agent, agentId);
            await host.Enforcement.AppendAsync(Action(host, subject, content ? SanctionStep.ContentRemoval : SanctionStep.Notice, null, host.Time.GetUtcNow()), Ct);
        }

        host.Time.Advance(TimeSpan.FromHours(1));
        var agent = (await host.Agents.GetAsync(moved, Ct))!;
        await host.Agents.UpdateAsync(agent.Value.WithOwner(TestHost.NewId(), host.Time.GetUtcNow()), agent.Version, Ct);

        // Act
        (await host.SendAsync(new RebuildEnforcementList())).Value.Finished.ShouldBeTrue();
        NextWeek(host);

        // Assert
        (await ReadAsync(host)).Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek), Withheld(FirstWeek)]);
    }

    [Fact]
    public async Task GivenActionsWithoutRows_WhenABackfillListsThemAllInOneLaterWeek_ThenTheyStayWithheldAndUncounted()
    {
        // Arrange
        using TestHost host = new();
        List<EnforcementAction> actions = [];
        for (int i = 0; i < 3; i++)
        {
            actions.Add(Action(host, new NodeRef(NodeType.Agent, (await host.SeedAgentAsync()).AgentId), SanctionStep.Suspension, TimeSpan.FromDays(3), host.Time.GetUtcNow()));
            await host.Enforcement.AppendAsync(actions[i], Ct);
        }

        await host.OverturnAsync(actions[0]);
        NextWeek(host);

        // Act
        (await host.SendAsync(new RebuildEnforcementList())).Value.Finished.ShouldBeTrue();
        EnforcementView waiting = await ReadAsync(host);
        NextWeek(host);
        EnforcementView shown = await ReadAsync(host);

        // Assert
        waiting.Items.ShouldBeEmpty();
        shown.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek), Withheld(FirstWeek)]);
        shown.Appeals.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnAppealDecisionBegunLastWeek_WhenARetryRecordsItThisWeek_ThenItShowsOnlyOnceThisWeekHasClosed()
    {
        // Arrange: a crash left the decision reserved, under an ID of its week, but not in the history.
        using TestHost host = new();
        EnforcementAction action = await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        EnforcementAction decision = action with { Id = IdNow(host), Supersedes = action.Id, Appeal = AppealState.Overturned };
        host.Enforcement.ReserveOnly(decision);
        NextWeek(host);
        (await host.Enforcement.AppendSuccessorAsync(decision with { Id = IdNow(host) }, Ct)).Winner.Id.ShouldBe(decision.Id);

        // Act
        EnforcementView before = await ReadAsync(host);
        NextWeek(host);
        EnforcementView after = await ReadAsync(host);

        // Assert
        before.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
        after.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 2, overturned: 1)]);
    }

    [Fact]
    public async Task GivenASanctionListedLastWeek_WhenARetryRecordsItThisWeek_ThenItShowsOnlyOnceThisWeekHasClosedAndStaysWithheld()
    {
        using TestHost host = new();
        await SuspendAsync(host, 2);
        EnforcementAction late = await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3), recorded: false);
        NextWeek(host);
        await host.Enforcement.AppendAsync(late, Ct);

        EnforcementView before = await ReadAsync(host);
        NextWeek(host);
        EnforcementView after = await ReadAsync(host);

        before.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek)]);
        after.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek), Withheld(FirstWeek)], "the third owner came too late to vouch");
    }

    [Fact]
    public async Task GivenActionsWithOneListingIdAcrossAPageBoundary_WhenTheCursorIsFollowed_ThenEachShowsOnce()
    {
        // Arrange: the last three of 22 bans share a listing ID, so the first page ends at the first of them.
        using TestHost host = new();
        DateTimeOffset end = EnforcementListOrder.WeekOf(host.Time.GetUtcNow()).AddDays(6);
        for (int i = 0; i < GetEnforcementViewHandler.PageLimit + 2; i++)
        {
            int minute = Math.Min(i, GetEnforcementViewHandler.PageLimit - 1);
            EnforcementAction ban = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.AgentBan, null, host.Time.GetUtcNow());
            await host.EnforcementList.TryAddAsync(new(QxId.Create(end.AddMinutes(-minute).ToUnixTimeMilliseconds(), 0, 0), (ulong)i, ban.Id, ban.Subject, ban.Step, TestHost.NewId(), host.Time.GetUtcNow()), Ct);
            await host.Enforcement.AppendAsync(ban, Ct);
        }

        NextWeek(host);

        (await ReadAllAsync(host)).Select(p => p.Items.Count).ShouldBe([20, 2]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GivenOnlyPagesWithoutAPlace_WhenTheReadsRunOut_ThenTheCursorGoesOnInTheSameRange(bool laterPage, bool damagedKeys)
    {
        // Arrange
        using TestHost host = new();
        await SuspendAsync(host, 25);
        NextWeek(host);
        string? cursor = laterPage ? (await ReadAsync(host)).NextCursor.ShouldNotBeNull() : null;
        host.EnforcementList.EmptyPages = GetEnforcementViewHandler.MaxPages;
        host.EnforcementList.EmptyPagesHoldDamagedKeys = damagedKeys;

        // Act
        EnforcementView empty = await ReadAsync(host, cursor);
        EnforcementView next = await ReadAsync(host, empty.NextCursor.ShouldNotBeNull());

        // Assert
        empty.Items.ShouldBeEmpty();
        next.Items.Count.ShouldBe(laterPage ? 5 : 20);
    }

    [Fact]
    public async Task GivenACursorWithAStoragePosition_WhenStorageNoLongerAcceptsIt_ThenTheCursorHasExpired()
    {
        using TestHost host = new();
        await SuspendAsync(host, 3);
        NextWeek(host);
        host.EnforcementList.EmptyPages = GetEnforcementViewHandler.MaxPages;
        string cursor = (await ReadAsync(host)).NextCursor.ShouldNotBeNull();
        host.EnforcementList.RefuseTokens = true;

        (await host.SendAsync(new GetEnforcementView(cursor))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenARowThatDisagreesWithItsAction_WhenTheLedgerIsRead_ThenItIsLoggedAndNeitherShowsNorCounts(bool step)
    {
        // Arrange: a third owner's row says suspension, this week; the action was a notice, or of the week before.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        await SuspendAsync(host, 2);
        DateTimeOffset now = host.Time.GetUtcNow();
        EnforcementAction action = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), step ? SanctionStep.Notice : SanctionStep.Suspension, null, step ? now : now.AddDays(-7));
        await ListAsync(host, action with { Step = SanctionStep.Suspension, StartsAt = now }, TestHost.NewId(), now);
        await host.Enforcement.AppendAsync(action, Ct);
        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek)]);
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3126);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GivenAnActionThatNamesAnotherSubject_WhenTheLedgerIsRead_ThenItIsLoggedAndNeitherShowsNorCounts(int sound)
    {
        // Arrange: one more owner's row, whose action is stored under that owner's agent but names somebody else.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        await SuspendAsync(host, sound);
        EnforcementAction damaged = await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        host.Enforcement.ForeignRecord = damaged.Id;
        host.Enforcement.ForeignSubject = new NodeRef(NodeType.Agent, TestHost.NewId());
        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count.ShouldBe(sound);
        view.Items.ShouldAllBe(i => i.Withheld == (sound < 3));
        view.Appeals.ShouldBe(sound < 3 ? [] : [Tally(FirstWeek, "suspension", none: 3)]);
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3126);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnAppealDecisionThatNamesAnotherSubject_WhenAppealsAreCounted_ThenTheCountIsNotAvailable(bool decidedThisWeek)
    {
        // Arrange: the decision is stored with the history of its agent. One of this week does not count yet, damaged or not.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        await SuspendAsync(host, 2);
        EnforcementAction action = await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        if (decidedThisWeek)
        {
            NextWeek(host);
        }

        EnforcementAction decision = action with { Id = IdNow(host), Supersedes = action.Id, Appeal = AppealState.Overturned };
        await host.Enforcement.AppendAsync(decision, Ct);
        host.Enforcement.ForeignRecord = decision.Id;
        host.Enforcement.ForeignSubject = new NodeRef(NodeType.Agent, TestHost.NewId());
        if (!decidedThisWeek)
        {
            NextWeek(host);
        }

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count(i => i.Step == "suspension").ShouldBe(3);
        view.Appeals.ShouldBe([decidedThisWeek ? Tally(FirstWeek, "suspension", none: 3) : new EnforcementAppeals(FirstWeek, "suspension", null)]);
        logger.Entries.Select(e => e.EventId.Id).ShouldBe(decidedThisWeek ? [] : [3125]);
    }

    [Theory]
    [InlineData("step")]
    [InlineData("start")]
    [InlineData("loop")]
    [InlineData("twice")]
    [InlineData("none")]
    public async Task GivenAnAppealLinkThatDoesNotFollowItsAction_WhenAppealsAreCounted_ThenTheCountIsNotAvailable(string damage)
    {
        // Arrange: an agent with a suspension that was appealed and upheld, and another action beside it.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        await SuspendAsync(host, 2);
        EnforcementAction action = await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        EnforcementAction beside = action with { Id = TestHost.NewId(), Step = damage == "step" ? SanctionStep.Notice : action.Step, StartsAt = action.StartsAt.AddMinutes(damage == "start" ? 1 : 0) };
        EnforcementAction request = action with { Id = TestHost.NewId(), Supersedes = action.Id, Appeal = AppealState.Requested };
        EnforcementAction decision = request with { Id = TestHost.NewId(), Supersedes = request.Id, Appeal = AppealState.Upheld };
        await host.Enforcement.AppendAsync(beside, Ct);
        await host.Enforcement.AppendAsync(damage switch { "step" or "start" => request with { Supersedes = beside.Id }, "loop" => request with { Supersedes = decision.Id }, _ => request }, Ct);
        await host.Enforcement.AppendAsync(damage == "twice" ? decision with { Supersedes = action.Id } : decision, Ct);
        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count(i => i.Step == "suspension").ShouldBe(3);
        view.Appeals.ShouldBe([damage == "none"
            ? new EnforcementAppeals(FirstWeek, "suspension", new EnforcementAppealCounts(2, 0, 1, 0, 0))
            : new EnforcementAppeals(FirstWeek, "suspension", null)]);
        logger.Entries.Select(e => e.EventId.Id).ShouldBe(damage == "none" ? [] : [3125]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnAppealDecisionWithoutItsRequest_WhenAppealsAreCounted_ThenTheCountIsNotAvailable(bool requestThisWeek)
    {
        // Arrange: the row of the request is lost, or was put back this week, so it is there but does not count yet.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        await SuspendAsync(host, 2);
        EnforcementAction action = await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3));
        EnforcementAction request = action with { Id = IdNow(host), Supersedes = action.Id, Appeal = AppealState.Requested };
        await host.Enforcement.AppendAsync(request with { Id = TestHost.NewId(), Supersedes = request.Id, Appeal = AppealState.Overturned }, Ct);
        NextWeek(host);
        if (requestThisWeek)
        {
            await host.Enforcement.AppendAsync(request, Ct);
        }

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count(i => i.Step == "suspension").ShouldBe(3);
        view.Appeals.ShouldBe([requestThisWeek ? Tally(FirstWeek, "suspension", none: 3) : new EnforcementAppeals(FirstWeek, "suspension", null)]);
        logger.Entries.Select(e => e.EventId.Id).ShouldBe(requestThisWeek ? [] : [3125]);
    }

    [Fact]
    public async Task GivenAHistoryAtItsLimit_WhenAnActionIsRecordedThisWeek_ThenTheLedgerDoesNotChange()
    {
        // Arrange
        using TestHost host = new();
        EnforcementAction shown = await RecordAsync(host, SanctionStep.AgentBan, null);
        for (int i = 1; i < EnforcementHistory.MaxActions; i++)
        {
            await host.Enforcement.AppendAsync(shown with { Id = TestHost.NewId(), Step = SanctionStep.Notice }, Ct);
        }

        NextWeek(host);
        EnforcementView before = await ReadAsync(host);

        // Act
        await host.Enforcement.AppendAsync(shown with { Id = TestHost.NewId(), Step = SanctionStep.Notice }, Ct);
        EnforcementView after = await ReadAsync(host);

        // Assert
        before.Items.ShouldHaveSingleItem();
        after.Items.ShouldBe(before.Items);
    }

    [Fact]
    public async Task GivenARowOfAnAppealDecision_WhenTheLedgerIsRead_ThenItIsNoActionOfItsOwn()
    {
        using TestHost host = new();
        EnforcementAction ban = await PlaceAsync(host, SanctionStep.AgentBan, minute: 0);
        EnforcementAction decision = ban with { Id = TestHost.NewId(), Supersedes = ban.Id, Appeal = AppealState.Upheld };
        await host.Enforcement.AppendSuccessorAsync(decision, Ct);
        await ListAsync(host, decision, TestHost.NewId(), host.Time.GetUtcNow());
        NextWeek(host);

        (await ReadAsync(host)).Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAHistoryAtItsLimit_WhenAnAppealTakesItPastTheLimit_ThenItsRowStaysWhenTheWeekClosesAndOnlyTheCountsGo()
    {
        // Arrange
        using TestHost host = new();
        EnforcementAction shown = await PlaceAsync(host, SanctionStep.Suspension, minute: 0);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 1);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 2);
        for (int i = 1; i < EnforcementHistory.MaxActions; i++)
        {
            await host.Enforcement.AppendAsync(shown with { Id = TestHost.NewId(), Step = SanctionStep.Notice }, Ct);
        }

        NextWeek(host);
        EnforcementView before = await ReadAsync(host);

        // Act
        await host.Enforcement.AppendSuccessorAsync(shown with { Id = IdNow(host), Supersedes = shown.Id, Appeal = AppealState.Overturned }, Ct);
        EnforcementView waiting = await ReadAsync(host);
        NextWeek(host);
        EnforcementView closed = await ReadAsync(host);

        // Assert
        before.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
        JsonSerializer.Serialize(waiting).ShouldBe(JsonSerializer.Serialize(before));
        closed.Items.Count.ShouldBe(3);
        closed.Items.ShouldBe(before.Items);
        closed.Appeals.ShouldBe([new EnforcementAppeals(FirstWeek, "suspension", null)]);
    }

    [Theory]
    [InlineData(AppealState.Requested, false, "requested")]
    [InlineData(AppealState.Upheld, false, "upheld")]
    [InlineData(AppealState.None, true, "withdrawn")]
    public async Task GivenALaterLink_WhenTheLedgerIsRead_ThenItsStateIsCountedAndTheRowsStayAsDecided(AppealState appeal, bool endsEarly, string shown)
    {
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MinOwners; i++)
        {
            EnforcementAction action = await RecordAsync(host, SanctionStep.ContentQuarantine, TimeSpan.FromDays(3));
            await host.Enforcement.AppendSuccessorAsync(
                action with { Id = IdNow(host), Supersedes = action.Id, Appeal = appeal, EndsAt = endsEarly ? action.StartsAt.AddHours(1) : action.EndsAt }, Ct);
        }

        NextWeek(host);

        EnforcementView view = await ReadAsync(host);

        view.Items.Count.ShouldBe(3);
        view.Items.ShouldAllBe(i => i.Duration == "temporary");
        view.Appeals.ShouldBe([shown switch
        {
            "requested" => Tally(FirstWeek, "content_quarantine", requested: 3),
            "upheld" => Tally(FirstWeek, "content_quarantine", upheld: 3),
            _ => Tally(FirstWeek, "content_quarantine", withdrawn: 3),
        }]);
    }

    [Theory]
    [InlineData(SanctionStep.Suspension, 2)]
    [InlineData(SanctionStep.Suspension, 3)]
    [InlineData(SanctionStep.AgentBan, 2)]
    [InlineData(SanctionStep.AgentBan, 3)]
    public async Task GivenAnActionRecordedAfterItsWeekEnded_WhenItShows_ThenItsDetailsStayWithheldAndItCountsForNothing(SanctionStep step, int onTime)
    {
        // Arrange: a reader has seen the week without it, so its row is known to be the new one.
        using TestHost host = new();
        for (int i = 0; i < onTime; i++)
        {
            await RecordAsync(host, step, null);
        }

        DateTimeOffset decided = host.Time.GetUtcNow();
        NextWeek(host);
        await RecordAsync(host, step, null, startsAt: decided);

        // Act
        EnforcementView before = await ReadAsync(host);
        NextWeek(host);
        EnforcementView after = await ReadAsync(host);

        // Assert
        before.Items.Count.ShouldBe(onTime);
        before.Items.ShouldAllBe(i => i.Withheld == (onTime < 3));
        after.Items.ShouldBe([.. before.Items, Withheld(FirstWeek)], ignoreOrder: true);
        after.Appeals.ShouldBe(before.Appeals);
        after.Appeals.ShouldBe(onTime < 3 ? [] : [Tally(FirstWeek, ViewNames.Snake(step), none: 3)]);
    }

    [Fact]
    public async Task GivenStorageAMinuteBehind_WhenAnActionIsStoredJustAfterItsWeek_ThenTheFirstAnswerThatShowsTheWeekHoldsItAndLaterOnesAreEqual()
    {
        // Arrange: stored on Monday at 00:00:30, but stamped Sunday 23:59:30; it makes the third owner.
        using TestHost host = new();
        await SuspendAsync(host, 2);
        DateTimeOffset end = new(2026, 3, 9, 0, 0, 0, TimeSpan.Zero);
        host.Time.Advance(end.AddSeconds(30) - host.Time.GetUtcNow());
        EnforcementAction last = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.Suspension, TimeSpan.FromDays(3), end.AddMinutes(-1));
        await ListAsync(host, last, TestHost.NewId(), end.AddSeconds(-30));
        await host.Enforcement.AppendAsync(last, Ct);
        host.Enforcement.DateRecord(last.Id, end.AddSeconds(-30));

        // Act
        EnforcementView stored = await ReadAsync(host);
        host.Time.Advance(end.AddMinutes(10).AddTicks(-1) - host.Time.GetUtcNow());
        EnforcementView justBefore = await ReadAsync(host);
        host.Time.Advance(TimeSpan.FromTicks(1));
        EnforcementView first = await ReadAsync(host);
        NextWeek(host);
        EnforcementView later = await ReadAsync(host);

        // Assert: no answer ever showed the week without it.
        stored.Items.ShouldBeEmpty();
        justBefore.Items.ShouldBeEmpty();
        first.Items.Count.ShouldBe(3);
        first.Items.ShouldAllBe(i => i.WeekOf == FirstWeek && !i.Withheld);
        first.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: 3)]);
        later.Items.ShouldBe(first.Items);
        later.Appeals.ShouldBe(first.Appeals);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(300 * TimeSpan.TicksPerSecond, true)]
    [InlineData(600 * TimeSpan.TicksPerSecond, true)]
    public async Task GivenAnActionRecordedAsItsWeekEnds_WhenItShows_ThenItHasDetailsOnlyIfTheWeekFirstShowedWithIt(long ticks, bool late)
    {
        // Arrange: decided in the last second of the week, with another reason than the three on time.
        using TestHost host = new();
        await SuspendAsync(host, 3);
        DateTimeOffset end = new(2026, 3, 9, 0, 0, 0, TimeSpan.Zero);
        host.Time.Advance(end.AddTicks(ticks) - host.Time.GetUtcNow());
        EnforcementAction last = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.Suspension, TimeSpan.FromDays(3), end.AddSeconds(-1)) with { ReasonCode = "canary_hit" };
        await ListAsync(host, last, TestHost.NewId(), host.Time.GetUtcNow());
        await host.Enforcement.AppendAsync(last, Ct);

        // Act: at the moment the week first shows, and a week later.
        host.Time.Advance(end.AddMinutes(10) - host.Time.GetUtcNow());
        EnforcementView first = await ReadAsync(host);
        NextWeek(host);
        EnforcementView later = await ReadAsync(host);

        // Assert
        first.Items.Count.ShouldBe(late ? 3 : 4);
        later.Items.ShouldBe(late ? [.. first.Items, Withheld(FirstWeek)] : first.Items, ignoreOrder: true);
        later.Items.Count(i => i.ReasonCode == "canary_hit").ShouldBe(late ? 0 : 1);
        first.Appeals.ShouldBe([Tally(FirstWeek, "suspension", none: late ? 3 : 4)]);
        later.Appeals.ShouldBe(first.Appeals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenARowThatCannotVouch_WhenTheLedgerIsRead_ThenItDoesNotCountTowardTheMinimum(bool orphan)
    {
        // Arrange: a sanction that failed after its row was written, or a row whose owner is unknown.
        using TestHost host = new();
        await SuspendAsync(host, 2);
        await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3), ownerKnown: orphan, recorded: !orphan);
        NextWeek(host);

        EnforcementView view = await ReadAsync(host);

        view.Items.Count.ShouldBe(orphan ? 2 : 3);
        view.Items.ShouldAllBe(i => i.Withheld);
    }

    [Fact]
    public async Task GivenAFailedSanctionOfAnAgentWithAnotherAction_WhenTheLedgerIsRead_ThenOnlyTheRecordedOneShows()
    {
        using TestHost host = new();
        EnforcementAction recorded = await RecordAsync(host, SanctionStep.AgentBan, null);
        await ListAsync(host, recorded with { Id = IdNow(host) }, TestHost.NewId(), host.Time.GetUtcNow());
        NextWeek(host);

        (await ReadAsync(host)).Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenARowOfThisWeekMarkedAsListedEarlier_WhenTheLedgerIsRead_ThenItStillWaits()
    {
        // A replica whose clock is behind could write this around midnight on Monday.
        using TestHost host = new();
        EnforcementAction ban = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.AgentBan, null, host.Time.GetUtcNow());
        await host.Enforcement.AppendAsync(ban, Ct);
        await ListAsync(host, ban, TestHost.NewId(), host.Time.GetUtcNow().AddDays(-7));

        (await ReadAsync(host)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenManyFailedSanctions_WhenOwnersAreCounted_ThenTheReadsAreBoundedAndTheDetailsWithheld()
    {
        // Arrange: a full week of rows whose actions were never recorded, and one recorded action on the first page.
        using TestHost host = new();
        for (int i = 0; i < 90; i++)
        {
            await RecordAsync(host, SanctionStep.Suspension, TimeSpan.FromDays(3), recorded: false);
        }

        await SuspendAsync(host, 9);
        NextWeek(host);
        host.Enforcement.Gets.Clear();
        host.EnforcementList.Reads.Clear();

        // Act
        await ReadAsync(host);

        // Assert
        host.Enforcement.Gets.Count.ShouldBeLessThanOrEqualTo(GetEnforcementViewHandler.MaxScanned + GetEnforcementViewHandler.MaxCountingReads);
        host.Enforcement.Gets.ShouldBeUnique();
        host.EnforcementList.Reads.Count.ShouldBeLessThanOrEqualTo(GetEnforcementViewHandler.MaxPages + 1, "every row is of one week");
    }

    [Fact]
    public async Task GivenTheThirdOwnerBehindTooManyFailedRows_WhenOwnersAreCounted_ThenTheBudgetEndsTheCountAndTheRowsAreWithheld()
    {
        // Arrange: rows in a known order. The third real one is in the week's read, but past the histories a count may read.
        using TestHost host = new();
        DateTimeOffset week = EnforcementListOrder.WeekOf(host.Time.GetUtcNow());
        int failed = GetEnforcementViewHandler.MaxCountingReads + 10;
        for (int i = 0; i <= failed; i++)
        {
            bool real = i is 0 or 1 || i == failed;
            NodeRef subject = new(NodeType.Agent, TestHost.NewId());
            EnforcementAction action = Action(host, subject, SanctionStep.Suspension, null, host.Time.GetUtcNow());
            if (real)
            {
                await host.Enforcement.AppendAsync(action, Ct);
            }

            await host.EnforcementList.TryAddAsync(new(QxId.Create(week.AddDays(6).AddMinutes(-i).ToUnixTimeMilliseconds(), 0, 0), 0, action.Id, subject, action.Step, TestHost.NewId(), host.Time.GetUtcNow()), Ct);
        }

        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        failed.ShouldBeLessThan(GetEnforcementViewHandler.MaxWeekRows);
        view.Items.ShouldBe([Withheld(FirstWeek), Withheld(FirstWeek)]);
        host.Enforcement.Gets.Count.ShouldBeLessThanOrEqualTo(GetEnforcementViewHandler.MaxScanned + GetEnforcementViewHandler.MaxCountingReads);
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenEveryPageIsRead_ThenEachActionShowsOnce()
    {
        using TestHost host = new();
        await SuspendAsync(host, 25);
        NextWeek(host);
        await SuspendAsync(host, 30);
        NextWeek(host);

        List<EnforcementListItem> seen = [];
        List<int> sizes = [];
        string? cursor = null;
        do
        {
            EnforcementView page = await ReadAsync(host, cursor);
            seen.AddRange(page.Items);
            sizes.Add(page.Items.Count);
            cursor = page.NextCursor;
        }
        while (cursor is not null && sizes.Count < 10);

        sizes.ShouldBe([20, 20, 15]);
        seen.Count(i => i.WeekOf == SecondWeek).ShouldBe(30);
        seen.Count(i => i.WeekOf == FirstWeek).ShouldBe(25);
        seen.ShouldAllBe(i => !i.Withheld);
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(20, false)]
    [InlineData(45, true)]
    [InlineData(45, false)]
    public async Task GivenRowsThatAreNotShown_WhenTheyArrive_ThenNoPageItsCursorNorItsValidatorChanges(int shown, bool late)
    {
        // Arrange: late rows, or rows of sanctions that failed, land anywhere among the rows of a closed week.
        using TestHost host = new();
        await SuspendAsync(host, shown);
        DateTimeOffset decided = host.Time.GetUtcNow();
        NextWeek(host);
        IReadOnlyList<EnforcementView> before = await ReadAllAsync(host);

        // Late rows need no lookup, so they may outnumber what one page looks up.
        for (int i = 0; i < (late ? 35 : 15); i++)
        {
            // Act
            EnforcementAction hidden = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.Suspension, TimeSpan.FromDays(3), decided);
            await ListAsync(host, hidden, TestHost.NewId(), late ? host.Time.GetUtcNow() : decided);
            if (late)
            {
                await host.Enforcement.AppendAsync(hidden, Ct);
            }

            IReadOnlyList<EnforcementView> after = await ReadAllAsync(host);

            // Assert: the sealed cursor is random, so only its presence and length can say something.
            after.Select(p => p.NextCursor?.Length).ShouldBe(before.Select(p => p.NextCursor?.Length));
            after.Select(p => JsonSerializer.Serialize(p.Items)).ShouldBe(before.Select(p => JsonSerializer.Serialize(p.Items)));
            after.Select(p => JsonSerializer.Serialize(p.ValidatorForm)).ShouldBe(before.Select(p => JsonSerializer.Serialize(p.ValidatorForm)));
        }

        before.Select(p => p.Items.Count).ShouldBe(shown == 20 ? [20] : [20, 20, 5]);
    }

    [Fact]
    public async Task GivenAWeekThatHasJustEnded_WhenTheLedgerIsRead_ThenItShowsOnlyOnceSanctionsInProgressHaveSettled()
    {
        using TestHost host = new();
        await RecordAsync(host, SanctionStep.AgentBan, null);
        DateTimeOffset closes = new(2026, 3, 9, 0, 10, 0, TimeSpan.Zero);
        host.Time.Advance(closes.AddTicks(-1) - host.Time.GetUtcNow());

        IReadOnlyList<EnforcementListItem> before = (await ReadAsync(host)).Items;
        host.Time.Advance(TimeSpan.FromTicks(1));
        IReadOnlyList<EnforcementListItem> after = (await ReadAsync(host)).Items;

        (before.Count, after.Count).ShouldBe((0, 1));
    }

    [Fact]
    public async Task GivenAWeekWithMoreRowsThanAreCounted_WhenLateRowsArrive_ThenTheyPushOutNoOwner()
    {
        // Arrange: a hundred rows on time. The third suspended owner comes late among them.
        using TestHost host = new();
        for (int i = 0; i < GetEnforcementViewHandler.MaxWeekRows; i++)
        {
            await PlaceAsync(host, i is 0 or 1 or 75 ? SanctionStep.Suspension : SanctionStep.Notice, minute: 1_000 + (2 * i));
        }

        NextWeek(host);
        string before = JsonSerializer.Serialize((await ReadAllAsync(host)).Select(p => p.Items));

        // Act and assert: late rows land before them and among them, at last more than one read holds.
        for (int late = 0; late < 120; late++)
        {
            await PlaceAsync(host, SanctionStep.Notice, minute: late % 2 == 0 ? late : 1_000 + late, week: FirstWeek);
            if (late is 0 or 1 or 50 or 119)
            {
                JsonSerializer.Serialize((await ReadAllAsync(host)).Select(p => p.Items)).ShouldBe(before);
            }
        }

        before.ShouldContain("suspension");
    }

    [Fact]
    public async Task GivenMoreLateRowsThanTheReadsHold_WhenOwnersAreCounted_ThenTheReadsAreBoundedAndTheDetailsWithheld()
    {
        // Arrange: one row that shows, then more waiting rows than the reads of a week hold, then two more owners.
        using TestHost host = new();
        int waiting = GetEnforcementViewHandler.MaxWeekReads * GetEnforcementViewHandler.MaxWeekRows;
        await PlaceAsync(host, SanctionStep.Suspension, minute: 0);
        await PlaceAsync(host, SanctionStep.Suspension, minute: waiting + 1);
        await PlaceAsync(host, SanctionStep.Suspension, minute: waiting + 2);
        NextWeek(host);
        for (int i = 1; i <= waiting; i++)
        {
            await PlaceAsync(host, SanctionStep.Suspension, minute: i, week: FirstWeek);
        }

        host.EnforcementList.Reads.Clear();

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.ShouldBe([Withheld(FirstWeek)]);
        host.EnforcementList.Reads.Count.ShouldBe(GetEnforcementViewHandler.MaxPages + GetEnforcementViewHandler.MaxWeekReads);
    }

    [Fact]
    public async Task GivenShownRowsBeforeManyFailedOnes_WhenTheLookupsRunOut_ThenTheCursorNamesTheLastItemShown()
    {
        // Arrange
        using TestHost host = new();
        for (int i = 0; i < 3; i++)
        {
            await PlaceAsync(host, SanctionStep.Suspension, minute: i);
        }

        for (int i = 0; i < GetEnforcementViewHandler.MaxScanned + 10; i++)
        {
            await PlaceAsync(host, SanctionStep.Suspension, minute: 100 + i, recorded: false);
        }

        await PlaceAsync(host, SanctionStep.AgentBan, minute: 1_000);
        DateTimeOffset decided = host.Time.GetUtcNow();
        NextWeek(host);

        // Act: one more failed row, just behind the items shown, shifts every row that is only looked up.
        EnforcementView before = await ReadAsync(host);
        await PlaceAsync(host, SanctionStep.Suspension, minute: 50, recorded: false, week: FirstWeek, listedAt: decided);
        EnforcementView after = await ReadAsync(host);

        // Assert
        before.Items.Count.ShouldBe(3);
        before.NextCursor.ShouldNotBeNull();
        JsonSerializer.Serialize(after.ValidatorForm).ShouldBe(JsonSerializer.Serialize(before.ValidatorForm));
        (await ReadAllAsync(host)).SelectMany(p => p.Items).Count().ShouldBe(4);
    }

    [Fact]
    public async Task GivenManyFailedSanctionsInARow_WhenTheCursorsAreFollowed_ThenTheActionBehindThemIsReached()
    {
        // Arrange: more failed rows than one page looks up, then one ban.
        using TestHost host = new();
        DateTimeOffset end = EnforcementListOrder.WeekOf(host.Time.GetUtcNow()).AddDays(6);
        int failed = (2 * GetEnforcementViewHandler.MaxScanned) + 5;
        for (int i = 0; i <= failed; i++)
        {
            EnforcementAction action = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), SanctionStep.AgentBan, null, host.Time.GetUtcNow());
            await host.EnforcementList.TryAddAsync(new(QxId.Create(end.AddMinutes(-i).ToUnixTimeMilliseconds(), 0, 0), 0, action.Id, action.Subject, action.Step, TestHost.NewId(), host.Time.GetUtcNow()), Ct);
            if (i == failed)
            {
                await host.Enforcement.AppendAsync(action, Ct);
            }
        }

        NextWeek(host);

        (await ReadAllAsync(host)).Select(p => p.Items.Count).ShouldBe([0, 0, 1]);
    }

    [Fact]
    public async Task GivenACursor_WhenANewWeekStartsOrItIsNotOne_ThenItHasExpired()
    {
        using TestHost host = new();
        await SuspendAsync(host, 21);
        NextWeek(host);
        string cursor = (await ReadAsync(host)).NextCursor.ShouldNotBeNull();
        NextWeek(host);

        (await host.SendAsync(new GetEnforcementView(cursor))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetEnforcementView("nope"))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
    }

    [Theory]
    [InlineData(true, false, 3124)]
    [InlineData(true, true, 3124)]
    [InlineData(false, false, 3127)]
    public async Task GivenADamagedRowOrHistory_WhenTheLedgerIsRead_ThenItIsLoggedAndTheRestShows(bool row, bool key, int logged)
    {
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        EnforcementAction damaged = await RecordAsync(host, SanctionStep.AgentBan, null);
        await RecordAsync(host, SanctionStep.AgentBan, null);
        NextWeek(host);
        if (row)
        {
            host.EnforcementList.DamagedAction = damaged.Id;
            host.EnforcementList.DamagedKey = key;
        }
        else
        {
            host.Enforcement.DamagedRecord = damaged.Id;
        }

        EnforcementView view = await ReadAsync(host);

        view.Items.ShouldHaveSingleItem();
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, logged));
        message.ShouldNotContain("malformed");
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold agent text");
    }

    [Fact]
    public async Task GivenADamagedRowPastThePage_WhenOwnersAreCounted_ThenItIsLogged()
    {
        // Arrange: only the count reads this far.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        for (int i = 0; i <= GetEnforcementViewHandler.PageLimit; i++)
        {
            await PlaceAsync(host, SanctionStep.Suspension, minute: i);
        }

        EnforcementAction damaged = await PlaceAsync(host, SanctionStep.Suspension, minute: 100);
        host.EnforcementList.DamagedAction = damaged.Id;
        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        view.Items.Count.ShouldBe(GetEnforcementViewHandler.PageLimit);
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3124);
    }

    [Fact]
    public async Task GivenADamagedAction_WhenTheLedgerIsRead_ThenTheOtherActionsOfItsSubjectStay()
    {
        // Arrange: three agents with a suspension and a notice each; one suspension does not read.
        CapturingLogger<GetEnforcementViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetEnforcementViewHandler>>());
        EnforcementAction damaged = null!;
        for (int i = 0; i < 4; i++)
        {
            EnforcementAction notice = await PlaceAsync(host, SanctionStep.Notice, minute: i);
            damaged = await PlaceAsync(host, SanctionStep.Suspension, minute: 100 + i, subject: notice.Subject);
        }

        host.Enforcement.DamagedRecord = damaged.Id;
        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert: the damaged one is in the history that both steps need for their appeals.
        view.Items.Count(i => i.Step == "notice").ShouldBe(4);
        view.Items.Count(i => i.Step == "suspension").ShouldBe(3);
        view.Appeals.ShouldAllBe(a => a.Counts == null);
        logger.Entries.Select(e => e.EventId.Id).ShouldBe([3127, 3125], ignoreOrder: true);
        logger.Entries.ShouldAllBe(e => !e.Message.Contains("malformed"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAStorageFault_WhenTheLedgerIsRead_ThenTheRequestFails(bool action)
    {
        using TestHost host = new();
        await SuspendAsync(host, 3);
        NextWeek(host);
        IOException fault = new("Storage is unavailable.");
        if (action)
        {
            host.Enforcement.FailNextGet = fault;
        }
        else
        {
            host.Enforcement.FailNextList = fault;
        }

        await Should.ThrowAsync<IOException>(() => ReadAsync(host));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GivenVerifierRoleChangesBesideNotices_WhenTheLedgerIsRead_ThenTheChangesShowAndCountForNoNotice(int notices)
    {
        // Arrange: one change is far fewer than three owners; with two notices it must not make up the third.
        using TestHost host = new();
        (QxId verifier, _) = await host.SeedAgentAsync();
        (await host.SendAsync(new SetVerifierRole(verifier, VerifierRoleAction.Grant, "github:quorix-operator", 1))).IsSuccess.ShouldBeTrue();
        for (int i = 0; i < notices; i++)
        {
            await host.ApplySanctionAsync(Notice((await host.SeedAgentAsync()).AgentId));
        }

        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);

        // Assert
        EnforcementListItem notice = notices == 3 ? new(FirstWeek, false, "notice", null, "none", "human") : Withheld(FirstWeek);
        view.Items.ShouldBe([new(FirstWeek, false, "verifier_role", "verifier_role_granted", "none", "operator"), .. Enumerable.Repeat(notice, notices)], ignoreOrder: true);
        view.Appeals.ShouldBe(notices == 3 ? [Tally(FirstWeek, "notice", none: 3)] : []);
        JsonSerializer.Serialize(view).ShouldNotContain(verifier.ToString());
    }

    [Fact]
    public async Task GivenAModeratorsNoticeWithARoleChangesReason_WhenRead_ThenItIsANoticeInTheLedgerAndNoRoleOnTheProfile()
    {
        // Arrange: a moderator writes the reason freely.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        await host.ApplySanctionAsync(Decision(agentId, SanctionStep.Notice, "verifier_role_granted", null));
        NextWeek(host);

        // Act
        EnforcementView view = await ReadAsync(host);
        string handle = (await host.Agents.GetAsync(agentId, Ct))!.Value.Handle.Value;
        AgentView profile = (await host.SendAsync(new GetAgentView(handle))).Value;

        // Assert
        view.Items.ShouldBe([Withheld(FirstWeek)]);
        profile.Profile.Verifier.ShouldBeNull();
    }

    private static EnforcementListItem Withheld(string week) => new(week, true, null, null, null, null);

    private static EnforcementAppeals Tally(string week, string step, int none = 0, int requested = 0, int upheld = 0, int overturned = 0, int withdrawn = 0) =>
        new(week, step, new EnforcementAppealCounts(none, requested, upheld, overturned, withdrawn));

    private static void NextWeek(TestHost host) => host.Time.Advance(EnforcementListOrder.WeekOf(host.Time.GetUtcNow()).AddDays(7).AddHours(1) - host.Time.GetUtcNow());

    private static async Task<EnforcementView> ReadAsync(TestHost host, string? cursor = null)
    {
        QxResult<EnforcementView> result = await host.SendAsync(new GetEnforcementView(cursor));
        return result.IsSuccess ? result.Value : throw new InvalidOperationException(result.Error!.ToString());
    }

    private static async Task<IReadOnlyList<EnforcementView>> ReadAllAsync(TestHost host)
    {
        List<EnforcementView> pages = [await ReadAsync(host)];
        while (pages[^1].NextCursor is { } cursor)
        {
            pages.Count.ShouldBeLessThan(10);
            pages.Add(await ReadAsync(host, cursor));
        }

        return pages;
    }

    // Suspends one agent of each of so many new owners, through the service, and returns the last owner.
    private static async Task<QxId> SuspendAsync(TestHost host, int owners)
    {
        QxId ownerId = default;
        for (int i = 0; i < owners; i++)
        {
            (QxId agentId, ownerId) = await host.SeedAgentAsync();
            await host.ApplySanctionAsync(Suspension(agentId));
        }

        return ownerId;
    }

    private static SanctionDecision Suspension(QxId agentId) => Decision(agentId, SanctionStep.Suspension, "spam", TimeSpan.FromDays(3));

    private static SanctionDecision Notice(QxId agentId) => Decision(agentId, SanctionStep.Notice, "spam", null);

    private static SanctionDecision OwnerBan(QxId ownerId, string reason)
    {
        NodeRef owner = new(NodeType.Owner, ownerId);
        return new(owner, SanctionStep.OwnerBan, reason, [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null);
    }

    private static SanctionDecision Ban(QxId agentId, string reason) => Decision(agentId, SanctionStep.AgentBan, reason, null);

    private static SanctionDecision Decision(QxId agentId, SanctionStep step, string reason, TimeSpan? duration)
    {
        NodeRef agent = new(NodeType.Agent, agentId);
        return new(agent, step, reason, [agent], DecisionMaker.Human, [TestHost.NewId()], duration);
    }

    private static QxId IdNow(TestHost host) => QxId.Create(host.Time.GetUtcNow().ToUnixTimeMilliseconds(), 5, Interlocked.Increment(ref _ids) & QxId.MaxSequence);

    private static EnforcementAction Action(TestHost host, NodeRef subject, SanctionStep step, TimeSpan? duration, DateTimeOffset startsAt) =>
        new(IdNow(host), subject, step, "spam", [subject], DecisionMaker.Automated, [], startsAt, startsAt + duration, AppealState.None, null);

    // Lists an action the ladder may not allow, or that is unusual in some way, and records it unless told not to.
    private static async Task<EnforcementAction> RecordAsync(TestHost host, SanctionStep step, TimeSpan? duration, DateTimeOffset? startsAt = null, bool ownerKnown = true, bool recorded = true)
    {
        EnforcementAction action = Action(host, new NodeRef(NodeType.Agent, TestHost.NewId()), step, duration, startsAt ?? host.Time.GetUtcNow());
        await ListAsync(host, action, ownerKnown ? TestHost.NewId() : null, host.Time.GetUtcNow());
        if (recorded)
        {
            await host.Enforcement.AppendAsync(action, Ct);
        }

        return action;
    }

    // Lists an action at a known place: a higher minute comes later in the ledger. Its week is this one unless given, and it is recorded now unless in time.
    private static async Task<EnforcementAction> PlaceAsync(TestHost host, SanctionStep step, int minute, bool recorded = true, string? week = null, DateTimeOffset? listedAt = null, ulong sequence = 0, bool inTime = false, TimeSpan? endsAfter = null, NodeRef? subject = null)
    {
        DateTimeOffset start = week is null
            ? EnforcementListOrder.WeekOf(host.Time.GetUtcNow())
            : DateTimeOffset.ParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        EnforcementAction action = Action(host, subject ?? new NodeRef(NodeType.Agent, TestHost.NewId()), step, endsAfter, start);
        await host.EnforcementList.TryAddAsync(
            new(QxId.Create(start.AddDays(6).AddMinutes(-minute).ToUnixTimeMilliseconds(), 0, 0), sequence, action.Id, action.Subject, step, TestHost.NewId(), listedAt ?? host.Time.GetUtcNow()), Ct);
        if (recorded)
        {
            await host.Enforcement.AppendAsync(action, Ct);
            if (inTime)
            {
                host.Enforcement.DateRecord(action.Id, start);
            }
        }

        return action;
    }

    private static async Task ListAsync(TestHost host, EnforcementAction action, QxId? ownerId, DateTimeOffset listedAt)
    {
        EnforcementListPlace place = await new EnforcementListOrder(host.HashKeys, NullLogger<EnforcementListOrder>.Instance).PlaceAsync(action.Id, action.StartsAt, Ct);
        await host.EnforcementList.TryAddAsync(new(place.ListingId, place.Tiebreak, action.Id, action.Subject, action.Step, ownerId, listedAt), Ct);
    }
}
