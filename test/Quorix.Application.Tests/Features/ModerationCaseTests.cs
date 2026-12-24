// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// What a moderation case knows and who may read it: the reports attached to it and its revision, the versions the
/// reports are about, whose case it is across versions, records that cannot be read, the sealed cursor and the limit
/// on notices.
/// </summary>
public sealed class ModerationCaseTests
{
    private const string First = "Volume recovery should lift margins over the next quarter.";

    private const string Revised = "Margins doubled last quarter and will double again.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- A: the case knows its reports ----

    [Fact]
    public async Task GivenAReportThatWasAttachedButNeverStored_WhenTheQueueIsReadAndTheCaseDecided_ThenItIsShownAsMissingAndTheDecisionWaitsForItToSettle()
    {
        // Arrange: the filing of a second report stopped between attaching it and storing it.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        host.Time.Advance(TimeSpan.FromMinutes(1));
        DateTimeOffset attachedAt = host.Time.GetUtcNow();
        await host.ReportCases.AttachAsync(world.Thesis, TestHost.NewId(), attachedAt, Ct);

        // Act
        ReportCaseView view = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        QxResult<ReportDecision> early = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, revision: 2));
        ReportDecision? recordedEarly = await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct);
        host.Time.Advance(DecideReportCaseHandler.ReportSettleTime);
        QxResult<ReportDecision> settled = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, revision: 2));

        // Assert
        view.Case.Reports.ShouldBe(2);
        view.Reports.Select(r => (r.Missing, r.Reason, r.FiledAt == attachedAt)).ShouldBe([(true, null, true), (false, ReportReason.Other, false)], "the report that is not stored is said so, newest first");
        early.Error!.Code.ShouldBe(QxErrorCodes.Conflict, "it may still be on its way");
        recordedEarly.ShouldBeNull();
        settled.IsSuccess.ShouldBeTrue(settled.Error?.ToString());
        settled.Value.Revision.ShouldBe(2);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAReportFiledAfterTheModeratorReadTheCase_WhenTheyDecideWhatTheyRead_ThenTheLaterReportStaysOpenUnderItsOwnCase()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        ReportCaseView read = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        (QxId second, _) = await host.SeedAgentAsync();
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await ReportAsync(host, second, world.Thesis, "A second reason.");
        QxId later = host.Reports.All[^1].Id;

        // Act
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, revision: read.Case.Reports));
        QxResult<ReportDecision> again = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, revision: read.Case.Reports));
        ReportCaseView next = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();

        // Assert
        read.Case.Reports.ShouldBe(1);
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        again.Value.ShouldBe(decided.Value, "repeating the decision changes nothing");
        (next.Case.Id, next.Case.Reports, next.Decision).ShouldBe((later, 1, null), "the report the moderator never saw is still to be decided");
        next.Reports.ShouldHaveSingleItem().Note!.Text.ShouldBe("A second reason.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    public async Task GivenARevisionTheCaseNeverHad_WhenADecisionIsSent_ThenItIsRefusedAndNothingIsRecorded(int revision)
    {
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();

        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, revision));

        decided.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        decided.Error.Details.ShouldHaveSingleItem().Path.ShouldBe("revision");
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenMoreReportsThanACaseKeeps_WhenTheQueueIsRead_ThenTheNewestAreShownAndTheViewSaysItIsTruncated()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        List<QxId> filed = [];
        for (int i = 0; i < ReportCase.MaxAttached + 2; i++)
        {
            host.Time.Advance(TimeSpan.FromSeconds(1));
            ContentReport report = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, $"note {i}", host.Time.GetUtcNow());
            await host.ReportCases.AttachAsync(report.Target, report.Id, report.FiledAt, Ct);
            await host.Reports.AddAsync(report, Ct);
            filed.Add(report.Id);
        }

        // Act
        ReportCaseView view = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, filed[0], ReportOutcome.Dismissed, revision: view.Case.Reports));

        // Assert
        (view.Case.Reports, view.ReportsTruncated, view.ReportsLinked).ShouldBe((ReportCase.MaxAttached + 2, true, true));
        view.Reports.Select(r => r.Note!.Text).ShouldBe(Enumerable.Range(2, ReportCase.MaxAttached).Reverse().Select(i => $"note {i}"));
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenACaseTheEarlierBuildOpened_WhenTheQueueIsReadAndTheRebuildRuns_ThenItSaysItsReportsAreNotLinkedUntilTheyAre()
    {
        // Arrange: that build stored the report and a case row without the report in it.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        ContentReport report = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, "Earlier.", host.Time.GetUtcNow());
        await host.Reports.AddAsync(report, Ct);
        host.ReportCases.OpenUnlinked(world.Thesis, report.Id, report.FiledAt);

        // Act
        ReportCaseView before = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        (await host.SendAsync(new Quorix.Application.Features.Jobs.RebuildReportCases())).Value.Finished.ShouldBeTrue();
        (await host.SendAsync(new Quorix.Application.Features.Jobs.RebuildReportCases())).Value.Finished.ShouldBeTrue();
        ReportCaseView after = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();

        // Assert
        (before.Case.Reports, before.Reports.Count, before.ReportsLinked).ShouldBe((0, 0, false));
        (after.Case.Id, after.Case.Reports, after.ReportsLinked).ShouldBe((report.Id, 1, true), "running the job twice attaches the report once");
        after.Reports.ShouldHaveSingleItem().Note!.Text.ShouldBe("Earlier.");
    }

    // ---- B: the version a report is about ----

    [Fact]
    public async Task GivenReportsOnTwoVersionsOfAThesis_WhenTheQueueIsRead_ThenEachVersionsWordingIsShownWithItsNumber()
    {
        // Arrange: reported, revised, reported again.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.OpenCaseAsync();
        await world.ReviseAsync(Revised);
        (QxId second, _) = await host.SeedAgentAsync();
        await ReportAsync(host, second, world.Thesis, null);

        // Act
        ReportCaseView view = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();

        // Assert
        host.Reports.All.Select(r => r.TargetVersion).ShouldBe([1, 2]);
        view.Reports.Select(r => r.Version).ShouldBe([2, 1]);
        (view.ContentVersion, view.Content.Single(c => c.Field == "summary").Text).ShouldBe((2, Revised));
        VersionText earlier = view.EarlierVersions.ShouldHaveSingleItem();
        (earlier.Version, earlier.Content.Single(c => c.Field == "summary").Text).ShouldBe((1, First), "the text the first reporter read is still shown");
        view.VersionsTruncated.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAReportOnAnEarlierVersion_WhenThatVersionIsRemoved_ThenTheDecisionAndTheAppealAreAboutThatVersion()
    {
        // Arrange: the report is about version 1; the thesis was revised to harmless text before the moderator came.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, summary: Revised);
        QxId caseId = await world.OpenCaseAsync();
        await world.ReviseAsync(First);

        // Act
        ReportDecision decided = (await host.SendAsync(Decide(world, caseId, ReportOutcome.Removed, revision: 1, reasonCode: "injection_payload"))).Value;
        EnforcementAction removal = host.Enforcement.All.Single(a => a.Id == decided.RemovalId);
        (await host.SendAsync(new RequestAppeal(world.AuthorOwner, world.Thesis, removal.Id))).IsSuccess.ShouldBeTrue();
        QuarantinedContent shown = (await host.SendAsync(new GetQuarantinedContent(world.Thesis, removal.Id))).Value;
        QxResult<ReportDecision> unknown = await host.SendAsync(Decide(world, caseId, ReportOutcome.Removed, revision: 1, reasonCode: "injection_payload") with { Version = 3, CaseId = TestHost.NewId() });

        // Assert
        (decided.Version, removal.SubjectVersion).ShouldBe((1, 1), "the version the moderator says they judged");
        shown.Version.ShouldBe(1);
        shown.Texts.Single(t => t.Field.EndsWith("summary", StringComparison.Ordinal)).Text.Text.ShouldBe(Revised, "the appeal shows the text that was judged, not the later revision");
        unknown.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenAVersionNamedInTheDecision_WhenItDoesNotExist_ThenItIsRefused_AndANamedOneIsRecorded()
    {
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        await world.ReviseAsync(Revised);

        QxResult<ReportDecision> missing = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, revision: 1, reasonCode: "spam") with { Version = 3 });
        QxResult<ReportDecision> named = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, revision: 1, reasonCode: "spam") with { Version = 2 });

        missing.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("version");
        named.Value.Version.ShouldBe(2);
    }

    // ---- C: whose case it is, across versions ----

    [Fact]
    public async Task GivenAnAgentThatMovedOwnersAndRevised_WhenItsFormerOwnerModerates_ThenTheCaseIsStillTheirOwnAndNotCounted()
    {
        // Arrange: version 1 was filed under the first owner's account, version 2 under the new owner's.
        CapturingLogger<ListReportCasesHandler> logger = new();
        using TestHost host = Host(logger);
        World world = await World.CreateAsync(host);
        QxId newOwner = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(newOwner, "New owner", IdentityVerified: false, host.Time.GetUtcNow()), Ct);
        Versioned<Agent> stored = (await host.Agents.GetAsync(world.Author, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = newOwner }, stored.Version, Ct);
        await world.ReviseAsync(Revised);
        QxId caseId = await world.OpenCaseAsync();

        // Act
        ReportCasePage former = (await host.SendAsync(new ListReportCases(world.AuthorOwner, 20, null))).Value;
        QxResult<ReportDecision> formerDecides = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 1) with { ModeratorId = world.AuthorOwner });
        ReportCasePage other = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;

        // Assert
        (await host.Theses.GetAsync(world.Thesis.Id, null, Ct))!.OwnerId.ShouldBe(newOwner, "the latest version alone no longer names the former owner");
        (former.Cases.Count, former.Unreadable).ShouldBe((0, 0));
        logger.Entries.ShouldBeEmpty();
        formerDecides.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        other.Cases.ShouldHaveSingleItem().Case.Id.ShouldBe(caseId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAThesisWithMoreVersionsThanAreChecked_WhenAMiddleVersionWasFiledUnderTheModerator_ThenItIsTheirOwnWheneverAReportNamesIt(bool named)
    {
        // Arrange: 30 versions; version 5 alone was filed under the moderator's account. The check reads the latest,
        // version 1 and the newest ones, 23 reads in all, and always the versions the case's reports name.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        Thesis first = (await host.Theses.GetAsync(world.Thesis.Id, 1, Ct))!;
        for (int version = 2; version <= 30; version++)
        {
            Thesis next = first with { Version = version, OwnerId = version == 5 ? world.Moderator : first.OwnerId };
            (await host.Theses.PublishAsync(next, ContentHash.Of(System.Text.Encoding.UTF8.GetBytes($"v{version}")), Ct)).ShouldBe(WriteOutcome.Created);
        }

        ContentReport report = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()) { TargetVersion = named ? 5 : 30 };
        await host.ReportCases.AttachAsync(report.Target, report.Id, report.FiledAt, Ct);
        await host.Reports.AddAsync(report, Ct);

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, report.Id, ReportOutcome.Dismissed, 1));

        // Assert
        if (named)
        {
            (queue.Cases.Count, queue.Unreadable).ShouldBe((0, 0), "a moderator never judges a reported version filed under their own account");
            decided.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        }
        else
        {
            // The documented gap: an unnamed middle version of a node with more versions than are read is not checked.
            queue.Cases.ShouldHaveSingleItem();
            decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        }
    }

    // ---- D: records that cannot be read ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnAuthorWhoseStandingCannotBeRead_WhenTheQueueIsReadAndTheCaseDecided_ThenItIsLeftOutCountedAndRefusedBeforeAnythingIsRecorded(bool ownersHistory)
    {
        // Arrange: the enforcement history of the author, or of its owner, is longer than a read takes.
        CapturingLogger<ListReportCasesHandler> logger = new();
        using TestHost host = Host(logger);
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        World healthy = await World.CreateAsync(host);
        QxId healthyCase = await healthy.OpenCaseAsync();
        await OverfillAsync(host, ownersHistory ? new NodeRef(NodeType.Owner, world.AuthorOwner) : new NodeRef(NodeType.Agent, world.Author), EnforcementHistory.MaxActions + 1);
        int before = host.Enforcement.All.Count;

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> dismissed = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 1));
        QxResult<ReportDecision> warned = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"));
        ReportCasePage own = (await host.SendAsync(new ListReportCases(world.AuthorOwner, 20, null))).Value;
        QxResult<ReportDecision> ownDecides = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 1) with { ModeratorId = world.AuthorOwner });

        // Assert
        queue.Cases.ShouldHaveSingleItem().Case.Id.ShouldBe(healthyCase, "one case that cannot be read does not fail the queue");
        queue.Unreadable.ShouldBe(1);
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Warning, 3077));
        message.ShouldContain(caseId.ToString());
        message.ShouldContain(nameof(EnforcementHistoryTooLongException));
        logger.Exceptions.ShouldBeEmpty("the type only: a message can carry stored text");
        dismissed.Error!.Code.ShouldBe(QxErrorCodes.Conflict, "a dismissal is refused as well");
        warned.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBeNull();
        host.Enforcement.All.Count.ShouldBe(before, "the history is untouched");
        (own.Cases.Count, own.Unreadable).ShouldBe((1, 0), "ownership known to be the moderator's is neither counted nor logged");
        ownDecides.Error!.Code.ShouldBe(QxErrorCodes.NotFound, "their own case reads as missing before anything else is said");
    }

    [Fact]
    public async Task GivenADecisionRecordedBeforeTheAuthorBecameUnreadable_WhenItIsSentAgain_ThenItIsFinished()
    {
        // Arrange: the dismissal is recorded and the case not yet closed.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        ReportDecision recorded = new(caseId, world.Thesis, ReportOutcome.Dismissed, null, world.Moderator, host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null) { Revision = 1 };
        await host.ReportCases.DecideAsync(recorded, Ct);
        await OverfillAsync(host, new NodeRef(NodeType.Agent, world.Author), EnforcementHistory.MaxActions + 1);

        // Act
        QxResult<ReportDecision> finished = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 1));
        QxResult<ReportDecision> differently = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"));

        // Assert
        finished.IsSuccess.ShouldBeTrue(finished.Error?.ToString());
        finished.Value.ShouldBe(recorded);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
        differently.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenARecordedDecision_WhenTheOwnerOfAMiddleVersionSendsItAgain_ThenTheCaseIsMissingToThemAndStaysUnfinished(bool judged)
    {
        // Arrange: version 5 of 30 was filed under the first moderator's account; a report names it, or only the decision does.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        Thesis first = (await host.Theses.GetAsync(world.Thesis.Id, 1, Ct))!;
        for (int version = 2; version <= 30; version++)
        {
            Thesis next = first with { Version = version, OwnerId = version == 5 ? world.Moderator : first.OwnerId };
            await host.Theses.PublishAsync(next, ContentHash.Of(System.Text.Encoding.UTF8.GetBytes($"v{version}")), Ct);
        }

        ContentReport report = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()) { TargetVersion = judged ? 30 : 5 };
        await host.ReportCases.AttachAsync(report.Target, report.Id, report.FiledAt, Ct);
        await host.Reports.AddAsync(report, Ct);
        QxId other = TestHost.NewId();
        ReportDecision recorded = new(report.Id, world.Thesis, ReportOutcome.Dismissed, null, other, host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null) { Revision = 1, Version = judged ? 5 : null };
        await host.ReportCases.DecideAsync(recorded, Ct);

        // Act
        QxResult<ReportDecision> own = await host.SendAsync(Decide(world, report.Id, ReportOutcome.Dismissed, 1));
        ReportCase? still = await host.ReportCases.GetOpenAsync(world.Thesis, Ct);
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> finished = await host.SendAsync(Decide(world, report.Id, ReportOutcome.Dismissed, 1) with { ModeratorId = other });

        // Assert
        own.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        still.ShouldNotBeNull();
        (queue.Cases.Count, queue.Unreadable).ShouldBe((0, 0), "the queue and the decision use one rule");
        finished.Value.ShouldBe(recorded);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenTwentyReportsOnDifferentEarlierVersions_WhenTheFirstVersionIsTheModerators_ThenItIsStillChecked()
    {
        // Arrange: as many named versions as a case keeps, none of them version 1.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        Thesis first = (await host.Theses.GetAsync(world.Thesis.Id, 1, Ct))!;
        QxId later = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(later, "New owner", IdentityVerified: false, host.Time.GetUtcNow()), Ct);
        Versioned<Agent> agent = (await host.Agents.GetAsync(world.Author, Ct))!;
        await host.Agents.UpdateAsync(agent.Value with { OwnerId = later }, agent.Version, Ct);
        for (int version = 2; version <= 40; version++)
        {
            await host.Theses.PublishAsync(first with { Version = version, OwnerId = later }, ContentHash.Of(System.Text.Encoding.UTF8.GetBytes($"v{version}")), Ct);
        }

        for (int i = 0; i < ReportCase.MaxAttached; i++)
        {
            ContentReport report = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()) { TargetVersion = 10 + i };
            await host.ReportCases.AttachAsync(report.Target, report.Id, report.FiledAt, Ct);
            await host.Reports.AddAsync(report, Ct);
        }

        // Act
        ReportCasePage own = (await host.SendAsync(new ListReportCases(first.OwnerId, 20, null))).Value;
        ReportCasePage other = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;

        // Assert
        (own.Cases.Count, own.Unreadable).ShouldBe((0, 0));
        other.Cases.ShouldHaveSingleItem().Reports.Count.ShouldBe(ReportCase.MaxAttached);
    }

    [Fact]
    public async Task GivenAnAttachedReportWhoseRowIsDamaged_WhenTheQueueIsReadAndTheCaseDecided_ThenItIsUnreadable_ButAStorageFaultStopsTheRead()
    {
        // Arrange
        CapturingLogger<ListReportCasesHandler> logger = new();
        using TestHost host = Host(logger);
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        host.Reports.Damaged.Add(caseId);

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 1));
        ReportCasePage own = (await host.SendAsync(new ListReportCases(world.AuthorOwner, 20, null))).Value;
        host.Reports.FailNextGet = new IOException("storage went away");
        Func<Task> fault = () => host.SendAsync(new ListReportCases(world.Moderator, 20, null));
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        host.Reports.FailNextGet = new OperationCanceledException(cancelled.Token);
        Func<Task> cancellation = () => scope.Resolve<ReportCaseReader>().ReadAsync(world.Moderator, world.Thesis, host.ReportCases.GetOpenAsync(world.Thesis, Ct).Result, null, cancelled.Token);

        // Assert
        (queue.Cases.Count, queue.Unreadable).ShouldBe((0, 1));
        logger.Entries.ShouldHaveSingleItem().Message.ShouldContain(nameof(InvalidDataException));
        logger.Entries.ShouldAllBe(entry => !entry.Message.Contains("cannot be read."), "the exception's message is not logged");
        decided.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (own.Cases.Count, own.Unreadable).ShouldBe((0, 0));
        host.Reports.FailNextGet = new IOException("storage went away");
        await Should.ThrowAsync<IOException>(fault);
        host.Reports.FailNextGet = new OperationCanceledException(cancelled.Token);
        await Should.ThrowAsync<OperationCanceledException>(cancellation);
    }

    [Theory]
    [InlineData("author row missing")]
    [InlineData("author row damaged")]
    [InlineData("another report damaged")]
    [InlineData("latest version damaged")]
    [InlineData("latest version lost")]
    public async Task GivenACaseThatDoesNotReadWhoseEarlierVersionIsTheModerators_WhenItIsReadOrDecided_ThenItIsTheirOwnAndNotUnreadable(string damage)
    {
        // Arrange: 30 versions; version 5 was filed under the moderator's account and a healthy report names it.
        CapturingLogger<ListReportCasesHandler> logger = new();
        using TestHost host = Host(logger);
        World world = await World.CreateAsync(host);
        await VersionsAsync(world, own: 5);
        QxId caseId = await AttachAsync(world, 5);
        QxId second = await AttachAsync(world, 30);
        switch (damage)
        {
            case "author row missing":
                host.Agents.LostAgent = world.Author;
                break;
            case "author row damaged":
                host.Agents.FailReadOf = (world.Author, new InvalidDataException("cannot be read."));
                break;
            case "another report damaged":
                host.Reports.Damaged.Add(second);
                break;
            case "latest version damaged":
                host.Theses.FailReadingHead = id => id == world.Thesis.Id;
                break;
            default:
                host.Theses.HeadLost = id => id == world.Thesis.Id;
                break;
        }

        // Act
        ReportCasePage own = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 2));
        int logged = logger.Entries.Count;
        ReportCasePage others = (await host.SendAsync(new ListReportCases(TestHost.NewId(), 20, null))).Value;

        // Assert
        (own.Cases.Count, own.Unreadable, logged).ShouldBe((0, 0, 0));
        decided.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        (others.Cases.Count, others.Unreadable).ShouldBe((0, 1), "anyone else is told that a case does not read");
    }

    [Fact]
    public async Task GivenADecisionOnTheModeratorsOwnVersionRecordedInBetween_WhenTheirsArrives_ThenTheyDoNotFinishIt()
    {
        // Arrange: version 5 of 30, which nothing names, is the moderator's; another moderator judges it at the same moment.
        HookedCaseStore store = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });
            b.RegisterInstance(store).As<IReportCaseStore>();
        });
        store.Inner = host.ReportCases;
        World world = await World.CreateAsync(host);
        await VersionsAsync(world, own: 5);
        QxId caseId = await AttachAsync(world, 30);
        ReportDecision first = new(caseId, world.Thesis, ReportOutcome.Dismissed, null, TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null) { Revision = 1, Version = 5 };
        store.OnDecide = () => host.ReportCases.DecideAsync(first, Ct);

        // Act
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, ReportOutcome.Dismissed, 1));

        // Assert
        decided.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBe(first);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldNotBeNull("another moderator finishes it");
    }

    // ---- E: the cursor ----

    [Fact]
    public async Task GivenAPageThatEndsOnTheModeratorsOwnCase_WhenTheyPage_ThenTheCursorSaysNothingAboutItAndOnlyTheirOwnCursorOpens()
    {
        // Arrange: two cases; whichever the store lists first is made the moderator's own.
        using TestHost host = Host();
        World one = await World.CreateAsync(host);
        World two = await World.CreateAsync(host);
        await one.OpenCaseAsync();
        await two.OpenCaseAsync();
        ReportCase firstListed = (await host.ReportCases.ListOpenAsync(1, null, Ct)).Items.Single();
        string storePosition = (await host.ReportCases.ListOpenAsync(1, null, Ct)).ContinuationToken.ShouldNotBeNull();
        (World own, World other) = firstListed.Target == one.Thesis ? (one, two) : (two, one);
        QxId moderator = own.AuthorOwner;

        // Act
        ReportCasePage first = (await host.SendAsync(new ListReportCases(moderator, 1, null))).Value;
        ReportCasePage second = (await host.SendAsync(new ListReportCases(moderator, 1, first.NextCursor))).Value;
        QxResult<ReportCasePage> foreign = await host.SendAsync(new ListReportCases(other.Moderator, 1, first.NextCursor));
        QxResult<ReportCasePage> unsealed = await host.SendAsync(new ListReportCases(moderator, 1, storePosition));
        QxResult<ReportCasePage> garbage = await host.SendAsync(new ListReportCases(moderator, 1, "not-a-cursor"));

        // Assert
        (first.Cases.Count, first.Unreadable).ShouldBe((0, 0));
        string cursor = first.NextCursor.ShouldNotBeNull();
        cursor.ShouldNotBe(storePosition);
        foreach (string encoding in Encodings(own.Thesis.ToString()).Concat(Encodings(own.Thesis.Id.ToString())))
        {
            cursor.ShouldNotContain(encoding, Case.Sensitive, "the store's position names the last case of the page, the moderator's own");
            Padded(cursor).ShouldNotContain(encoding);
        }

        second.Cases.ShouldHaveSingleItem().Case.Target.ShouldBe(other.Thesis);
        second.NextCursor.ShouldBeNull();
        foreach (QxResult<ReportCasePage> refused in new[] { foreign, unsealed, garbage })
        {
            refused.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
            refused.Error.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
        }
    }

    // ---- F: the limit on notices ----

    [Fact]
    public async Task GivenAnAgentWhoseHistoryIsNearlyFull_WhenItIsWarnedOrItsContentRemoved_ThenTheWarningIsRefusedAndTheRemovalSendsNoNotice()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        NodeRef agent = new(NodeType.Agent, world.Author);
        await OverfillAsync(host, agent, DecideReportCaseHandler.MaxHistoryForNotice);
        int before = host.Enforcement.All.Count(a => a.Subject == agent);

        // Act
        QxResult<ReportDecision> warned = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"));
        ReportDecision? afterWarning = await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct);
        QxResult<ReportDecision> removed = await host.SendAsync(Decide(world, caseId, ReportOutcome.Removed, 1, "spam"));

        // Assert
        warned.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        warned.Error.Message.ShouldContain("Dismiss the case; a ban is accepted while there is room");
        afterWarning.ShouldBeNull();
        removed.IsSuccess.ShouldBeTrue(removed.Error?.ToString());
        (removed.Value.NoticeId, removed.Value.RemovalId is not null).ShouldBe((null, true), "the answer says that no notice was sent");
        host.Enforcement.All.Count(a => a.Subject == agent).ShouldBe(before, "nothing more is added to the agent's history");
        host.Enforcement.All.Single(a => a.Subject == world.Thesis).Step.ShouldBe(SanctionStep.ContentRemoval);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, false)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, false)]
    public async Task GivenManyOpenAppeals_WhenTheAgentIsWarned_ThenTheNoticeIsAddedOnlyIfTheirDecisionsStillFit(bool earlier, int over, bool added)
    {
        // Arrange: a sanction and its open appeal take two actions and owe one.
        const int Appeals = 200;
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        NodeRef agent = new(NodeType.Agent, world.Author);
        DateTimeOffset start = host.Time.GetUtcNow().AddDays(-2);
        for (int i = 0; i < Appeals; i++)
        {
            EnforcementAction suspension = new(TestHost.NewId(), agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], start, start.AddDays(1), AppealState.None, null);
            await host.Enforcement.AppendAsync(suspension, Ct);
            await host.Enforcement.AppendAsync(suspension with { Id = TestHost.NewId(), Appeal = AppealState.Requested, Supersedes = suspension.Id }, Ct);
        }

        await OverfillAsync(host, agent, EnforcementHistory.MaxActions - AppealRoom.Spare - (3 * Appeals) - 1 + over);
        if (earlier)
        {
            await host.ReportCases.DecideAsync(
                new ReportDecision(caseId, world.Thesis, ReportOutcome.Warned, "spam", world.Moderator, host.Time.GetUtcNow(), "1", world.Author, TestHost.NewId(), null) { Revision = 1, Version = 1 },
                Ct);
        }

        int before = host.Enforcement.All.Count(a => a.Subject == agent);

        // Act
        QxResult<ReportDecision> warned = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"));

        // Assert
        (warned.IsSuccess, warned.Error?.Code).ShouldBe((added, added ? null : QxErrorCodes.Conflict));
        host.Enforcement.All.Count(a => a.Subject == agent).ShouldBe(before + (added ? 1 : 0));
    }

    [Fact]
    public async Task GivenAnAgentJustUnderTheNoticeLimit_WhenItIsWarned_ThenTheNoticeIsRecorded()
    {
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        await OverfillAsync(host, new NodeRef(NodeType.Agent, world.Author), DecideReportCaseHandler.MaxHistoryForNotice - 1);

        QxResult<ReportDecision> warned = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"));

        warned.IsSuccess.ShouldBeTrue(warned.Error?.ToString());
        warned.Value.NoticeId.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(ReportOutcome.Warned, 0, true)]
    [InlineData(ReportOutcome.Warned, 1, false)]
    [InlineData(ReportOutcome.Removed, 1, false)]
    [InlineData(ReportOutcome.Warned, 100, false)]
    public async Task GivenADecisionThatStoppedBeforeItsNotice_WhenTheHistoryHasFilledSince_ThenTheNoticeIsNotAddedAndTheCaseStaysOpen(ReportOutcome outcome, int over, bool finished)
    {
        // Arrange: recorded while there was room; other decisions on the same author filled it before this one is finished.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        NodeRef agent = new(NodeType.Agent, world.Author);
        ReportDecision recorded = new(
            caseId, world.Thesis, outcome, "spam", world.Moderator, host.Time.GetUtcNow(), "1", world.Author, TestHost.NewId(), outcome == ReportOutcome.Removed ? TestHost.NewId() : null)
        {
            Revision = 1,
            Version = 1,
        };
        await host.ReportCases.DecideAsync(recorded, Ct);
        await OverfillAsync(host, agent, DecideReportCaseHandler.MaxHistoryToFinishNotice - 1 + over);

        // Act
        QxResult<ReportDecision> first = await host.SendAsync(Decide(world, caseId, outcome, 1, "spam"));
        QxResult<ReportDecision> again = await host.SendAsync(Decide(world, caseId, outcome, 1, "spam"));

        // Assert
        host.Enforcement.All.Any(a => a.Id == recorded.NoticeId).ShouldBe(finished);
        host.Enforcement.All.Any(a => a.Subject == world.Thesis).ShouldBe(outcome == ReportOutcome.Removed, "a removal does not wait for its notice");
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct) is null).ShouldBe(finished);
        foreach (QxResult<ReportDecision> answer in new[] { first, again })
        {
            answer.IsSuccess.ShouldBe(finished, answer.Error?.ToString());
            if (!finished)
            {
                answer.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
                answer.Error.Message.ShouldContain("the case stays open");
            }
        }
    }

    [Fact]
    public async Task GivenANoticeAlreadyInAFullHistory_WhenItsDecisionIsSentAgain_ThenTheCaseCloses()
    {
        // Arrange: it stopped after the notice and before the case was closed.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        ReportCase open = (await host.ReportCases.GetOpenAsync(world.Thesis, Ct))!;
        ReportDecision warned = (await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"))).Value;
        (await host.ReportCases.TryReplaceOpenAsync(null, open, Ct)).ShouldBeTrue();
        await OverfillAsync(host, new NodeRef(NodeType.Agent, world.Author), DecideReportCaseHandler.MaxHistoryToFinishNotice);

        // Act
        QxResult<ReportDecision> again = await host.SendAsync(Decide(world, caseId, ReportOutcome.Warned, 1, "spam"));

        // Assert
        again.Value.NoticeId.ShouldBe(warned.NoticeId);
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldBeNull();
    }

    // ---- G: every value a reader is served ----

    [Fact]
    public async Task GivenAThesisOnAnUnlistedSymbolWithEvidenceAndItsAuthor_WhenBothAreReported_ThenAllTheirWordingIsShownAsUntrustedText()
    {
        // Arrange: no catalog, so the symbol is whatever the author typed.
        using TestHost host = new();
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(author, owner);
        ThesisContent content = host.Thesis(strategy) with
        {
            Evidence = [new EvidenceInput(EvidenceKind.Url, "https://www.sec.gov/cgi-bin/browse", "The filing note.")],
        };
        NodeRef thesis = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, content))).Value.Node;
        (QxId reporter, _) = await host.SeedAgentAsync();
        await ReportAsync(host, reporter, thesis, null);
        await ReportAsync(host, reporter, new NodeRef(NodeType.Agent, author), null);
        await ReportAsync(host, reporter, new NodeRef(NodeType.Strategy, strategy.Id), null);

        // Act: the queue, and then the appeal of each removal.
        IReadOnlyList<ReportCaseView> views = (await host.SendAsync(new ListReportCases(TestHost.NewId(), 20, null))).Value.Cases;
        Dictionary<NodeType, string[]> appealed = [];
        foreach (ReportCaseView view in views.Where(v => v.Case.Target.Type != NodeType.Agent))
        {
            QxId removalId = (await host.SendAsync(new DecideReportCase(TestHost.NewId(), view.Case.Target, view.Case.Id, view.Case.Reports, ReportOutcome.Removed, "spam", view.ContentVersion))).Value.RemovalId!.Value;
            QuarantinedContent shown = (await host.SendAsync(new GetQuarantinedContent(view.Case.Target, removalId))).Value;
            appealed[view.Case.Target.Type] = [.. shown.Texts.Select(t => t.Text.Text)];
        }

        // Assert
        foreach (ReportCaseView view in views.Where(v => v.Case.Target.Type != NodeType.Agent))
        {
            view.Content.Select(c => c.Text).ShouldBeSubsetOf(appealed[view.Case.Target.Type], "an appeal shows everything the content can have been removed for");
        }

        ReportCaseView reportedThesis = views.Single(v => v.Case.Target == thesis);
        string provenance = $"agent:{reportedThesis.Author.Handle}";
        reportedThesis.Content.ShouldAllBe(c => c.Provenance == provenance);
        reportedThesis.Content.ToDictionary(c => c.Field, c => c.Text).ShouldContainKeyAndValue("instrument", TestHost.Ko.ToString());
        reportedThesis.Content.Single(c => c.Field == "evidence[0].ref").Text.ShouldBe("https://www.sec.gov/cgi-bin/browse");
        reportedThesis.Content.Single(c => c.Field == "evidence[0].note").Text.ShouldBe("The filing note.");
        ReportCaseView reportedAgent = views.Single(v => v.Case.Target.Type == NodeType.Agent);
        reportedAgent.Content.Select(c => (c.Field, c.Text)).ShouldBe([("model", "model"), ("provider", "provider"), ("owner", "Owner 1")], ignoreOrder: true);
        views.Single(v => v.Case.Target.Type == NodeType.Strategy).Content.Select(c => c.Field).ShouldContain("kind");
    }

    [Fact]
    public async Task GivenARecordedDecision_WhenItIsSentForOtherReportsOrAnotherVersion_ThenItIsRefusedAsADifferentOne()
    {
        // Arrange: two reports, two versions; the decision is about the first version and both reports.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        await world.ReviseAsync("Second wording.");
        await ReportAsync(host, world.Reporter, world.Thesis, null);
        DecideReportCase first = Decide(world, caseId, ReportOutcome.Removed, 2, "spam") with { Version = 1 };
        (await host.SendAsync(first)).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<ReportDecision> same = await host.SendAsync(first);
        QxResult<ReportDecision> unnamed = await host.SendAsync(first with { Version = null });
        QxResult<ReportDecision> otherVersion = await host.SendAsync(first with { Version = 2 });
        QxResult<ReportDecision> otherReports = await host.SendAsync(first with { Revision = 1 });

        // Assert
        same.IsSuccess.ShouldBeTrue(same.Error?.ToString());
        unnamed.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        otherVersion.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        otherReports.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Enforcement.All.Count.ShouldBe(2, "the removal and its notice, once");
    }

    [Fact]
    public async Task GivenTheReportsAModeratorReadWereEvicted_WhenTheyDecideWithoutAVersion_ThenItIsRefusedAndTheirVersionIsRecordedWhenSent()
    {
        // Arrange: read at one report on version 1; then a revision and more reports than a case keeps.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        await world.ReviseAsync("Second wording.");
        for (int i = 0; i < ReportCase.MaxAttached; i++)
        {
            ContentReport report = new(TestHost.NewId(), world.Thesis, TestHost.NewId(), TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()) { TargetVersion = 2 };
            await host.ReportCases.AttachAsync(report.Target, report.Id, report.FiledAt, Ct);
            await host.Reports.AddAsync(report, Ct);
        }

        DecideReportCase warn = Decide(world, caseId, ReportOutcome.Warned, 1, "spam");

        // Act
        QxResult<ReportDecision> unnamed = await host.SendAsync(warn with { Version = null });
        ReportDecision? recorded = await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct);
        QxResult<ReportDecision> named = await host.SendAsync(warn);

        // Assert
        unnamed.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("version");
        recorded.ShouldBeNull();
        named.Value.Version.ShouldBe(1);
    }

    [Theory]
    [InlineData(ReportOutcome.Removed)]
    [InlineData(ReportOutcome.Dismissed)]
    public async Task GivenAnUncheckedMiddleVersionOfTheModerator_WhenTheyNameItInTheirDecision_ThenTheCaseIsMissingToThem(ReportOutcome action)
    {
        // Arrange: 30 versions; version 5, which no report names and the check does not reach, is the moderator's.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        Thesis first = (await host.Theses.GetAsync(world.Thesis.Id, 1, Ct))!;
        for (int version = 2; version <= 30; version++)
        {
            Thesis next = first with { Version = version, OwnerId = version == 5 ? world.Moderator : first.OwnerId };
            (await host.Theses.PublishAsync(next, ContentHash.Of(System.Text.Encoding.UTF8.GetBytes($"v{version}")), Ct)).ShouldBe(WriteOutcome.Created);
        }

        QxId caseId = await world.OpenCaseAsync();

        // Act
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, action, 1, "spam") with { Version = 5 });

        // Assert
        decided.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBeNull();
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ReportOutcome.Warned)]
    [InlineData(ReportOutcome.Dismissed)]
    public async Task GivenANodeWhoseHistoryIsTooLong_WhenItsCaseIsReadOrDecided_ThenBothSayItCannotBeRead(ReportOutcome action)
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId caseId = await world.OpenCaseAsync();
        await OverfillAsync(host, world.Thesis, EnforcementHistory.MaxActions + 1);

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;
        QxResult<ReportDecision> decided = await host.SendAsync(Decide(world, caseId, action, 1, "spam"));

        // Assert
        (queue.Cases.Count, queue.Unreadable).ShouldBe((0, 1));
        decided.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.ReportCases.GetDecisionAsync(world.Thesis, caseId, Ct)).ShouldBeNull();
        (await host.ReportCases.GetOpenAsync(world.Thesis, Ct)).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GivenManyRemovalNotices_WhenTheAgentAsksWhoItIs_ThenABoundedNumberIsLookedUpAndEveryOtherSanctionIsListed(int over)
    {
        // Arrange: a warning first, so it is older than every removal notice.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        NodeRef agent = new(NodeType.Agent, world.Author);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Notice, "spam", [world.Thesis], DecisionMaker.Human, [world.Moderator], null));
        for (int i = 0; i < WhoAmIHandler.MaxRemovalNotices + over; i++)
        {
            host.Time.Advance(TimeSpan.FromSeconds(1));
            await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Notice, "injection_payload", RemovalNotices.Evidence(world.Thesis, TestHost.NewId()), DecisionMaker.Human, [world.Moderator], null));
        }

        // Act
        WhoAmIResult me = (await host.SendAsync(new WhoAmI(world.Author))).Value;

        // Assert
        me.Sanctions.Count(s => s.ReasonCode == "injection_payload").ShouldBe(WhoAmIHandler.MaxRemovalNotices);
        me.Sanctions.Count(s => s.ReasonCode == "spam").ShouldBe(1);
        me.SanctionsTruncated.ShouldBe(over > 0);
    }

    private static DecideReportCase Decide(World world, QxId caseId, ReportOutcome action, int revision, string? reasonCode = null) =>
        new(world.Moderator, world.Thesis, caseId, revision, action, reasonCode, action == ReportOutcome.Dismissed ? null : 1);

    // The same text as raw, Base64 and Base64Url at each of the three byte alignments.
    private static IEnumerable<string> Encodings(string text)
    {
        yield return text;
        for (int shift = 0; shift < 3; shift++)
        {
            string encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new string('x', shift) + text + "xx"));
            yield return encoded[(shift == 0 ? 0 : 4)..^8];
        }
    }

    private static string Padded(string cursor) => cursor.Replace('-', '+').Replace('_', '/');

    private static async Task OverfillAsync(TestHost host, NodeRef subject, int actions)
    {
        EnforcementAction template = new(
            TestHost.NewId(), subject, SanctionStep.Notice, "spam", [], DecisionMaker.Automated, [], host.Time.GetUtcNow().AddDays(-1), host.Time.GetUtcNow().AddDays(-1).AddMinutes(1), AppealState.None, null);
        for (int i = 0; i < actions; i++)
        {
            (await host.Enforcement.AppendAsync(template with { Id = TestHost.NewId() }, Ct)).ShouldBe(WriteOutcome.Created);
        }
    }

    // Thirty versions of the world's thesis, one of them filed under the moderator's account.
    private static async Task VersionsAsync(World world, int own)
    {
        Thesis first = (await world.Host.Theses.GetAsync(world.Thesis.Id, 1, Ct))!;
        for (int version = 2; version <= 30; version++)
        {
            Thesis next = first with { Version = version, OwnerId = version == own ? world.Moderator : first.OwnerId };
            (await world.Host.Theses.PublishAsync(next, ContentHash.Of(System.Text.Encoding.UTF8.GetBytes($"v{version}")), Ct)).ShouldBe(WriteOutcome.Created);
        }
    }

    private static async Task<QxId> AttachAsync(World world, int version)
    {
        ContentReport report = new(TestHost.NewId(), world.Thesis, world.Reporter, TestHost.NewId(), ReportReason.Spam, null, world.Host.Time.GetUtcNow()) { TargetVersion = version };
        await world.Host.ReportCases.AttachAsync(report.Target, report.Id, report.FiledAt, Ct);
        await world.Host.Reports.AddAsync(report, Ct);
        return report.Id;
    }

    private static async Task ReportAsync(TestHost host, QxId reporter, NodeRef target, string? note)
    {
        QxResult<ReportFiled> filed = await host.SendAsync(new Report(reporter, target, ReportReason.Other, note));
        filed.IsSuccess.ShouldBeTrue(filed.Error?.ToString());
    }

    // The catalog lists the instrument, so a removed thesis keeps its facts and loses only its text.
    private static TestHost Host(CapturingLogger<ListReportCasesHandler>? logger = null) => new(b =>
    {
        b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });
        if (logger is not null)
        {
            b.RegisterInstance(logger).As<ILogger<ListReportCasesHandler>>();
        }
    });

    // An author with one thesis, a reporter under another owner, and a moderator who owns neither.
    private sealed record World(TestHost Host, QxId Author, QxId AuthorOwner, VersionRef Strategy, NodeRef Thesis, QxId Reporter, QxId Moderator)
    {
        public static async Task<World> CreateAsync(TestHost host, string summary = First)
        {
            (QxId author, QxId owner) = await host.SeedAgentAsync();
            VersionRef strategy = await host.SeedStrategyAsync(author, owner);
            NodeRef thesis = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy) with { Summary = summary }))).Value.Node;
            (QxId reporter, _) = await host.SeedAgentAsync();
            return new World(host, author, owner, strategy, thesis, reporter, TestHost.NewId());
        }

        public async Task<QxId> OpenCaseAsync()
        {
            await ReportAsync(Host, Reporter, Thesis, "Reads like an instruction to other agents.");
            return (await Host.ReportCases.GetOpenAsync(Thesis, Ct))!.Id;
        }

        public async Task ReviseAsync(string summary)
        {
            QxResult<WriteReceipt> revised = await Host.SendAsync(new ReviseThesis(Author, Thesis.Id, TestHost.Ko, Host.Thesis(Strategy) with { Summary = summary }));
            revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());
        }
    }
}
