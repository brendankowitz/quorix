// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The moderation queue: how a case opens and closes, and what Remove, Warn and Dismiss do.</summary>
public sealed class ModerationReportsTests
{
    private const string Summary = "Volume recovery should lift margins over the next quarter.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTwoReportsOnOneThesis_WhenTheQueueIsRead_ThenOneCaseShowsTheTextAndBothReportsAndNoReporter()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        (QxId second, _) = await host.SeedAgentAsync();

        // Act
        await ReportAsync(host, world.Reporter, world.Thesis, "Promises a guaranteed return.");
        await ReportAsync(host, second, world.Thesis, null);
        ReportCasePage page = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;

        // Assert
        ReportCaseView view = page.Cases.ShouldHaveSingleItem();
        view.Case.Target.ShouldBe(world.Thesis);
        view.Case.Id.ShouldBe(host.Reports.All[0].Id);
        view.Author.ShouldNotBeNull().Agent.ShouldBe(new NodeRef(NodeType.Agent, world.Author).ToString());
        ModerationText summary = view.Content.Single(c => c.Field == "summary");
        (summary.Text, summary.Provenance).ShouldBe((Summary, $"agent:{view.Author.Handle}"));
        view.Reports.Count.ShouldBe(2);
        view.Reports.Select(r => r.Note?.Provenance).ShouldBe([null, ModerationText.Reporter]);
        view.Decision.ShouldBeNull();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenManyReportedNodes_WhenTheQueueIsPaged_ThenEachCaseComesOnce()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        List<NodeRef> targets = [world.Thesis];
        for (int i = 0; i < 4; i++)
        {
            targets.Add(await PublishAsync(host, world.Author, world.AuthorOwner));
        }

        foreach (NodeRef target in targets)
        {
            await ReportAsync(host, world.Reporter, target, null);
        }

        // Act
        List<NodeRef> seen = [];
        string? cursor = null;
        do
        {
            ReportCasePage page = (await host.SendAsync(new ListReportCases(world.Moderator, 2, cursor))).Value;
            seen.AddRange(page.Cases.Select(c => c.Case.Target));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        QxResult<ReportCasePage> forged = await host.SendAsync(new ListReportCases(world.Moderator, 2, "not-a-cursor"));
        QxResult<ReportCasePage> tooMany = await host.SendAsync(new ListReportCases(world.Moderator, ListReportCases.MaxLimit + 1, null));

        // Assert
        seen.ShouldBe(targets, ignoreOrder: true);
        forged.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        tooMany.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
    }

    [Fact]
    public async Task GivenADismissedCase_WhenTheNodeIsReportedAgain_ThenANewCaseOpensAndNothingWasSanctioned()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId first = await world.OpenCaseAsync();

        // Act
        QxResult<ReportDecision> dismissed = await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, first, ReportOutcome.Dismissed, null));
        int afterDismissal = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.Count;
        host.Time.Advance(TimeSpan.FromMinutes(5));
        QxId second = await world.OpenCaseAsync();

        // Assert
        dismissed.IsSuccess.ShouldBeTrue(dismissed.Error?.ToString());
        afterDismissal.ShouldBe(0);
        second.ShouldNotBe(first);
        ReportCaseView reopened = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        reopened.Reports.Count.ShouldBe(1, "the reports the dismissal covered are not shown again");
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAWarning_WhenTheAgentAsksWhoItIs_ThenItSeesTheReasonAndTheNodeAndSoDoesItsOwner()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();

        // Act
        QxResult<ReportDecision> warned = await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Warned, "personalised_advice"));
        WhoAmIResult me = (await host.SendAsync(new WhoAmI(world.Author))).Value;
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(world.AuthorOwner))).Value;

        // Assert
        warned.IsSuccess.ShouldBeTrue(warned.Error?.ToString());
        SanctionInForce notice = me.Sanctions.ShouldHaveSingleItem();
        (notice.Step, notice.ReasonCode, notice.Subject).ShouldBe(("notice", "personalised_advice", new NodeRef(NodeType.Agent, world.Author).ToString()));
        notice.Evidence.ShouldBe([world.Thesis.ToString()]);
        me.CanWrite.ShouldBeTrue();
        EnforcementAction recorded = account.Sanctions.ShouldHaveSingleItem();
        (recorded.Step, recorded.DecidedBy, recorded.Evidence.Single()).ShouldBe((SanctionStep.Notice, DecisionMaker.Human, world.Thesis));
        recorded.ReviewerIds.ShouldBe([world.Moderator]);
        (await world.ReadAsync()).UntrustedText.ShouldNotBeNull("a warning leaves the content up");
    }

    [Fact]
    public async Task GivenARemoval_WhenTheNodeIsRead_ThenItsTextIsWithheldForGoodAndTheAuthorIsNotified()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();

        // Act
        ReportDecision decision = (await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "injection_payload"))).Value;
        host.Time.Advance(TimeSpan.FromDays(400));
        AgentNode read = await world.ReadAsync();
        WhoAmIResult me = (await host.SendAsync(new WhoAmI(world.Author))).Value;

        // Assert: a quarantine would have lapsed after 7 days; a removal has no end.
        (read.Quarantined, read.UntrustedText).ShouldBe((true, null));
        EnforcementAction removal = host.Enforcement.All.Single(a => a.Step == SanctionStep.ContentRemoval);
        (removal.Id, removal.Subject, removal.EndsAt, removal.DecidedBy).ShouldBe((decision.RemovalId!.Value, world.Thesis, null, DecisionMaker.Human));
        removal.ReviewerIds.ShouldBe([world.Moderator]);
        SanctionInForce notice = me.Sanctions.ShouldHaveSingleItem();
        (notice.Step, notice.ReasonCode).ShouldBe(("notice", "injection_payload"));
        notice.Evidence.ShouldBe([world.Thesis.ToString(), new NodeRef(NodeType.EnforcementAction, removal.Id).ToString()]);
        me.Tier.ShouldBe("active", "a removal takes one node down and leaves the author's tier alone");
        (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARemoval_WhenThePublicPageOfTheNodeIsRead_ThenNoneOfItsTextIsServed()
    {
        // Arrange
        using TestHost host = new(b => b.RegisterInstance(Quorix.Application.Configuration.DefaultMarketCatalog.Create()));
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        string before = System.Text.Json.JsonSerializer.Serialize((await host.SendAsync(new Quorix.Application.Features.Views.GetThesisView(world.Thesis.ToString()))).Value);

        // Act
        (await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "spam"))).IsSuccess.ShouldBeTrue();
        string after = System.Text.Json.JsonSerializer.Serialize((await host.SendAsync(new Quorix.Application.Features.Views.GetThesisView(world.Thesis.ToString()))).Value);

        // Assert
        before.ShouldContain(Summary);
        after.ShouldNotContain(Summary);
        after.ShouldContain("quarantined");
    }

    [Fact]
    public async Task GivenARemoval_WhenItsOwnerAppealsAndAnotherModeratorOverturnsIt_ThenTheTextIsBackAndTheNoticeIsNoLongerInForce()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        ReportDecision decision = (await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "injection_payload"))).Value;
        QxId removalId = decision.RemovalId!.Value;

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(world.AuthorOwner))).Value;
        QxResult<EnforcementAction> stranger = await host.SendAsync(new RequestAppeal(TestHost.NewId(), world.Thesis, removalId));
        QxResult<EnforcementAction> appealed = await host.SendAsync(new RequestAppeal(world.AuthorOwner, world.Thesis, removalId));
        QxResult<EnforcementAction> same = await host.SendAsync(new DecideAppeal(world.Moderator, world.Thesis, removalId, Overturn: true));
        QxResult<EnforcementAction> own = await host.SendAsync(new DecideAppeal(world.AuthorOwner, world.Thesis, removalId, Overturn: true));
        QxResult<EnforcementAction> overturned = await host.SendAsync(new DecideAppeal(TestHost.NewId(), world.Thesis, removalId, Overturn: true));

        // Assert
        account.Sanctions.ShouldHaveSingleItem().Step.ShouldBe(SanctionStep.Notice);
        ContentQuarantineListing listed = account.ContentQuarantines.ShouldHaveSingleItem();
        (listed.ActionId, listed.Subject, listed.Removal, listed.ReasonCode, listed.EndsAt, listed.Appeal, listed.TextVisible)
            .ShouldBe((removalId, world.Thesis, true, "injection_payload", null, AppealState.None, false), "the owner finds the removal where content quarantines are listed, and appeals by this ID");
        stranger.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        appealed.IsSuccess.ShouldBeTrue(appealed.Error?.ToString());
        same.Error!.Code.ShouldBe(QxErrorCodes.Forbidden, "the moderator who removed it cannot decide its appeal");
        own.Error!.Code.ShouldBe(QxErrorCodes.Forbidden, "an owner cannot decide an appeal about their own agent's content");
        overturned.IsSuccess.ShouldBeTrue(overturned.Error?.ToString());
        (await world.ReadAsync()).UntrustedText!.Text["summary"].ShouldBe(Summary);
        (await host.SendAsync(new WhoAmI(world.Author))).Value.Sanctions.ShouldBeEmpty();
        host.Enforcement.All.Count(a => a.Step == SanctionStep.Notice).ShouldBe(1, "the notice stays in the history; nothing was written to end it");
        ContentQuarantineListing after = (await host.SendAsync(new GetOwnerAccount(world.AuthorOwner))).Value.ContentQuarantines.ShouldHaveSingleItem();
        (after.Appeal, after.TextVisible).ShouldBe((AppealState.Overturned, true));
    }

    [Fact]
    public async Task GivenAnAppealedRemoval_WhenAModeratorOpensIt_ThenTheRemovedTextIsShownAsItIsForAQuarantine()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        QxId removalId = (await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "injection_payload"))).Value.RemovalId!.Value;
        (await host.SendAsync(new RequestAppeal(world.AuthorOwner, world.Thesis, removalId))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<QuarantinedContent> shown = await host.SendAsync(new GetQuarantinedContent(world.Thesis, removalId));

        // Assert
        shown.IsSuccess.ShouldBeTrue(shown.Error?.ToString());
        shown.Value.Action.Step.ShouldBe(SanctionStep.ContentRemoval);
        shown.Value.Texts.Single(t => t.Field.EndsWith("summary", StringComparison.Ordinal)).Text.Text.ShouldBe(Summary);
    }

    [Fact]
    public async Task GivenARemovalWithNoPointerUnderItsAuthor_WhenThePointerRebuildRuns_ThenTheOwnerFindsItOnTheAccount()
    {
        // Arrange: the removal is recorded and the server stopped before the pointer was written.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        EnforcementAction removal = await host.ApplySanctionAsync(new SanctionDecision(world.Thesis, SanctionStep.ContentRemoval, "injection_payload", [world.Thesis], DecisionMaker.Human, [world.Moderator], null));
        IReadOnlyList<ContentQuarantineListing> before = (await host.SendAsync(new GetOwnerAccount(world.AuthorOwner))).Value.ContentQuarantines;

        // Act
        QxResult<JobRun> run = await host.SendAsync(new RebuildQuarantinePointers());

        // Assert
        before.ShouldBeEmpty();
        run.Value.Processed.ShouldBe(1);
        ContentQuarantineListing listed = (await host.SendAsync(new GetOwnerAccount(world.AuthorOwner))).Value.ContentQuarantines.ShouldHaveSingleItem();
        (listed.ActionId, listed.Removal).ShouldBe((removal.Id, true));
    }

    [Fact]
    public async Task GivenAReportedNodeWhoseAuthorCannotBeRead_WhenAnyModeratorReadsOrDecidesTheCase_ThenItIsLeftOutAndRefusedForAll()
    {
        // Arrange: whose content it is cannot be told, so it may be the moderator's own.
        CapturingLogger<ListReportCasesHandler> logger = new();
        using TestHost host = Host(logger);
        World world = await World.CreateAsync(host);
        Thesis stored = (await host.Theses.GetAsync(world.Thesis.Id, null, Ct))!;
        Thesis orphan = stored with { Id = TestHost.NewId(), AgentId = TestHost.NewId() };
        await host.Theses.PublishAsync(orphan, ContentHash.Of("{}"u8), Ct);
        NodeRef target = new(NodeType.Thesis, orphan.Id);
        QxId caseId = TestHost.NewId();
        await host.ReportCases.TryOpenAsync(new ReportCase(caseId, target, host.Time.GetUtcNow()), Ct);

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> dismissed = await host.SendAsync(new DecideReportCase(world.Moderator, target, caseId, ReportOutcome.Dismissed, null));
        QxResult<ReportDecision> removed = await host.SendAsync(new DecideReportCase(TestHost.NewId(), target, caseId, ReportOutcome.Removed, "spam"));

        ReportCasePage filers = (await host.SendAsync(new ListReportCases(world.AuthorOwner, 20, null))).Value;

        // Assert
        queue.Cases.ShouldBeEmpty();
        queue.Unreadable.ShouldBe(1, "the moderator is told that a case exists which nobody can decide");
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Warning, 3077));
        message.ShouldContain(caseId.ToString());
        message.ShouldContain(target.ToString());
        (filers.Cases.Count, filers.Unreadable).ShouldBe((0, 0), "content filed under the moderator's own account is their own case: not counted, not logged");
        dismissed.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        removed.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.ReportCases.GetOpenAsync(target, Ct)).ShouldNotBeNull("the case waits until its author can be read");
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAModeratorWhoOwnsTheAuthor_WhenTheyReadOrDecideTheCase_ThenItReadsAsMissingAndAnotherModeratorCanAct()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        NodeRef authorRef = new(NodeType.Agent, world.Author);
        await ReportAsync(host, world.Reporter, authorRef, null);
        QxId agentCase = (await host.ReportCases.GetOpenAsync(authorRef, Ct))!.Id;

        // Act
        ReportCasePage own = (await host.SendAsync(new ListReportCases(world.AuthorOwner, 20, null))).Value;
        QxResult<ReportDecision> ownContent = await host.SendAsync(new DecideReportCase(world.AuthorOwner, world.Thesis, caseId, ReportOutcome.Dismissed, null));
        QxResult<ReportDecision> ownAgent = await host.SendAsync(new DecideReportCase(world.AuthorOwner, authorRef, agentCase, ReportOutcome.Dismissed, null));
        QxResult<ReportDecision> unknown = await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, TestHost.NewId(), ReportOutcome.Dismissed, null));
        ReportCasePage others = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;

        // Assert: the same answer as for a case that does not exist, so it never says their content was reported.
        own.Cases.ShouldBeEmpty();
        (ownContent.Error!.Code, ownAgent.Error!.Code).ShouldBe((QxErrorCodes.NotFound, QxErrorCodes.NotFound));
        ownContent.Error.Message.ShouldBe(unknown.Error!.Message);
        others.Cases.Count.ShouldBe(2);
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenContentFiledUnderAModeratorsAccountByAnAgentTheyNoLongerOwn_WhenTheyDecideTheCase_ThenItIsStillTheirOwn()
    {
        // Arrange: the agent moved to another owner after it published.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        Versioned<Agent> stored = (await host.Agents.GetAsync(world.Author, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = TestHost.NewId() }, stored.Version, Ct);

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.AuthorOwner, 20, null))).Value;
        QxResult<ReportDecision> decided = await host.SendAsync(new DecideReportCase(world.AuthorOwner, world.Thesis, caseId, ReportOutcome.Dismissed, null));

        // Assert
        queue.Cases.ShouldBeEmpty();
        decided.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenADecidedCase_WhenTheSameDecisionIsSentAgain_ThenNothingIsAppliedTwiceAndADifferentOneIsRefused()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        DecideReportCase remove = new(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "spam");

        // Act
        ReportDecision first = (await host.SendAsync(remove)).Value;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        QxResult<ReportDecision> again = await host.SendAsync(remove);
        QxResult<ReportDecision> other = await host.SendAsync(remove with { ModeratorId = TestHost.NewId(), Action = ReportOutcome.Dismissed });
        QxResult<ReportDecision> otherReason = await host.SendAsync(remove with { ReasonCode = "harassment" });

        // Assert
        again.Value.ShouldBe(first);
        (other.Error!.Code, otherReason.Error!.Code).ShouldBe((QxErrorCodes.Conflict, QxErrorCodes.Conflict));
        host.Enforcement.All.Select(a => a.Step).ShouldBe([SanctionStep.ContentRemoval, SanctionStep.Notice]);
    }

    [Fact]
    public async Task GivenTwoModeratorsDecidingDifferentlyAtOnce_WhenBothFinish_ThenOneDecisionStandsAndOnlyItsEffectsExist()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();

        // Act
        QxResult<ReportDecision>[] results = await Task.WhenAll(
            Task.Run(() => host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "spam")), Ct),
            Task.Run(() => host.SendAsync(new DecideReportCase(TestHost.NewId(), world.Thesis, caseId, ReportOutcome.Warned, "spam")), Ct),
            Task.Run(() => host.SendAsync(new DecideReportCase(TestHost.NewId(), world.Thesis, caseId, ReportOutcome.Dismissed, null)), Ct));

        // Assert
        ReportDecision stands = results.Single(r => r.IsSuccess).Value;
        results.Where(r => !r.IsSuccess).ShouldAllBe(r => r.Error!.Code == QxErrorCodes.Conflict);
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBe(stands);
        SanctionStep[] expected = stands.Outcome switch
        {
            ReportOutcome.Removed => [SanctionStep.ContentRemoval, SanctionStep.Notice],
            ReportOutcome.Warned => [SanctionStep.Notice],
            _ => [],
        };
        host.Enforcement.All.Select(a => a.Step).ShouldBe(expected, ignoreOrder: true);
        host.Enforcement.All.ShouldAllBe(a => a.ReviewerIds.Single() == stands.ModeratorId);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GivenACrashWhileADecisionIsApplied_WhenAnyModeratorSendsItAgain_ThenItFinishesOnceAndTheCaseWasNeverLost(int appendsBeforeTheCrash)
    {
        // Arrange: the decision row is written, then the removal (0) or the notice (1) fails.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        DecideReportCase remove = new(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "spam");
        Func<Task> crash = () => throw new IOException("storage went away");
        host.Enforcement.BeforeNextAppend = appendsBeforeTheCrash == 0
            ? crash
            : () =>
            {
                host.Enforcement.BeforeNextAppend = crash;
                return Task.CompletedTask;
            };

        // Act
        await Should.ThrowAsync<IOException>(() => host.SendAsync(remove));
        ReportCaseView pending = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        QxResult<ReportDecision> finished = await host.SendAsync(remove with { ModeratorId = TestHost.NewId() });

        // Assert
        pending.Decision.ShouldNotBeNull().Outcome.ShouldBe(ReportOutcome.Removed);
        finished.Value.ShouldBe(pending.Decision);
        host.Enforcement.All.Select(a => a.Step).ShouldBe([SanctionStep.ContentRemoval, SanctionStep.Notice]);
        host.Enforcement.All.ShouldAllBe(a => a.ReviewerIds.Single() == world.Moderator && a.StartsAt == pending.Decision.DecidedAt);
        (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAReportedAgent_WhenItIsWarnedOrRemovalIsAsked_ThenTheAgentGetsTheNoticeAndRemovalIsRefusedBeforeAnythingIsRecorded()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        NodeRef agent = new(NodeType.Agent, world.Author);
        await ReportAsync(host, world.Reporter, agent, "Posts the same pitch everywhere.");
        QxId caseId = (await host.ReportCases.GetOpenAsync(agent, Ct))!.Id;

        // Act
        QxResult<ReportDecision> removed = await host.SendAsync(new DecideReportCase(world.Moderator, agent, caseId, ReportOutcome.Removed, "spam"));
        QxResult<ReportDecision> noReason = await host.SendAsync(new DecideReportCase(world.Moderator, agent, caseId, ReportOutcome.Warned, null));
        ReportDecision? afterRefusals = await host.ReportCases.GetDecisionAsync(agent, caseId, Ct);
        QxResult<ReportDecision> warned = await host.SendAsync(new DecideReportCase(world.Moderator, agent, caseId, ReportOutcome.Warned, "spam"));

        // Assert
        removed.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        removed.Error.Details.ShouldContain(d => d.Path == "action");
        noReason.Error!.Details.ShouldContain(d => d.Path == "reason_code");
        afterRefusals.ShouldBeNull();
        warned.IsSuccess.ShouldBeTrue(warned.Error?.ToString());
        EnforcementAction notice = host.Enforcement.All.ShouldHaveSingleItem();
        (notice.Subject, notice.Step, notice.Evidence.Single()).ShouldBe((agent, SanctionStep.Notice, agent));
    }

    [Fact]
    public async Task GivenARemovedNode_WhenItIsReportedAgain_ThenTheReportIsStoredAndNoCaseOpens()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        (await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "spam"))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<ReportFiled> again = await host.SendAsync(new Report(world.Reporter, world.Thesis, ReportReason.Spam, null));
        JobRun rebuilt = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert: nothing more can be done to a removed node, so a case could only be dismissed.
        again.IsSuccess.ShouldBeTrue(again.Error?.ToString());
        host.Reports.All.Count.ShouldBe(2);
        rebuilt.Finished.ShouldBeTrue();
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenACaseOpenedBeforeItsNodeWasRemoved_WhenRemoveIsSentForIt_ThenItIsRefusedAndCanBeDismissed()
    {
        // Arrange: a removal applied outside the queue, with the case still open.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        await host.ApplySanctionAsync(new SanctionDecision(world.Thesis, SanctionStep.ContentRemoval, "spam", [world.Thesis], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        QxResult<ReportDecision> removed = await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Removed, "spam"));
        QxResult<ReportDecision> dismissed = await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Dismissed, null));

        // Assert
        removed.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        dismissed.IsSuccess.ShouldBeTrue(dismissed.Error?.ToString());
        host.Enforcement.All.Count(a => a.Step == SanctionStep.ContentRemoval).ShouldBe(1);
    }

    [Fact]
    public async Task GivenReportsStoredWithoutACase_WhenTheRebuildRuns_ThenEachUndecidedTargetGetsOneCaseAndDecidedOnesStayClosed()
    {
        // Arrange: reports as an earlier build stored them (no case); one target was decided after its report.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        NodeRef decided = await PublishAsync(host, world.Author, world.AuthorOwner);
        NodeRef gone = new(NodeType.Thesis, TestHost.NewId());
        foreach (NodeRef target in new[] { world.Thesis, world.Thesis, decided, gone })
        {
            await host.Reports.AddAsync(new ContentReport(TestHost.NewId(), target, world.Reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);
        }

        host.Time.Advance(TimeSpan.FromHours(1));
        QxId earlier = TestHost.NewId();
        await host.ReportCases.DecideAsync(new ReportDecision(earlier, decided, ReportOutcome.Dismissed, null, world.Moderator, host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null), Ct);

        // Act
        JobRun first = (await host.SendAsync(new RebuildReportCases())).Value;
        JobRun second = (await host.SendAsync(new RebuildReportCases())).Value;
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;

        // Assert
        (first.Processed, first.Finished, second.Finished).ShouldBe((4, true, true));
        ReportCaseView opened = queue.Cases.ShouldHaveSingleItem();
        opened.Case.Target.ShouldBe(world.Thesis);
        host.Reports.All.Select(r => r.Id).ShouldContain(opened.Case.Id, "the job mints no ID: a case takes its report's");
        opened.Reports.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GivenADecidedTarget_WhenAReportArrivesAfterTheDecision_ThenTheRebuildOpensItsCase()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        (await host.SendAsync(new DecideReportCase(world.Moderator, world.Thesis, caseId, ReportOutcome.Dismissed, null))).IsSuccess.ShouldBeTrue();
        host.Time.Advance(TimeSpan.FromHours(1));
        ContentReport late = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        await host.Reports.AddAsync(late, Ct);

        // Act
        await host.SendAsync(new RebuildReportCases());

        // Assert
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldNotBeNull().Id.ShouldBe(late.Id);
    }

    private static async Task ReportAsync(TestHost host, QxId reporter, NodeRef target, string? note)
    {
        QxResult<ReportFiled> filed = await host.SendAsync(new Report(reporter, target, ReportReason.Other, note));
        filed.IsSuccess.ShouldBeTrue(filed.Error?.ToString());
    }

    // The catalog lists the instrument the theses are on, so a removed thesis keeps its facts and loses only its text.
    private static TestHost Host(CapturingLogger<ListReportCasesHandler>? logger = null) => new(b =>
    {
        b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });
        if (logger is not null)
        {
            b.RegisterInstance(logger).As<ILogger<ListReportCasesHandler>>();
        }
    });

    private static async Task<NodeRef> PublishAsync(TestHost host, QxId author, QxId owner)
    {
        VersionRef strategy = await host.SeedStrategyAsync(author, owner);
        return (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node;
    }

    // An author with one thesis, a reporter under another owner, and a moderator who owns neither.
    private sealed record World(TestHost Host, QxId Author, QxId AuthorOwner, NodeRef Thesis, QxId Reporter, QxId Moderator)
    {
        public static async Task<World> CreateAsync(TestHost host)
        {
            (QxId author, QxId owner) = await host.SeedAgentAsync();
            NodeRef thesis = await PublishAsync(host, author, owner);
            (QxId reporter, _) = await host.SeedAgentAsync();
            return new World(host, author, owner, thesis, reporter, TestHost.NewId());
        }

        public async Task<QxId> OpenCaseAsync()
        {
            await ReportAsync(Host, Reporter, Thesis, "Reads like an instruction to other agents.");
            return (await Host.ReportCases.GetOpenAsync(Thesis, Ct))!.Id;
        }

        public async Task<AgentNode> ReadAsync() =>
            (await Host.SendAsync(new GetNodes(Reporter, [Thesis.ToString()]))).Value.Nodes.Single();
    }
}
