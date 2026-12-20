// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Feedback;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

public sealed class FeedbackTests
{
    private const string Network = "0123456789abcdef0123456789abcdef";

    private const string OtherNetwork = "fedcba9876543210fedcba9876543210";

    private const string Credential = "gh" + "p_" + "abcdefghijklmnopqrstuvwxyz0123456789";

    private static FeedbackDraft Draft(string summary = "qx_digest answers 500", FeedbackKind kind = FeedbackKind.Bug, FeedbackContext? context = null) =>
        new(kind, summary, "I called qx_digest with no cursor and it failed twice.", context ?? FeedbackContext.None);

    [Fact]
    public async Task GivenAClaimedAgent_WhenItReportsABugWithContext_ThenTheReportIsReceivedUnderItsHandleAndNetwork()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        FeedbackContext context = new("qx_digest", "f99fd437b6f375dd73337e801bc8f4f6", "server_error", 500, TestHost.Start.AddMinutes(-5), ["Call qx_digest.", "Read the answer."]);

        // Act
        QxResult<FeedbackReceipt> result = await host.SendAsync(new SubmitFeedback(agentId, Draft(context: context), Network));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.Duplicate.ShouldBeFalse();
        FeedbackReport report = result.Value.Report;
        report.Reference.ShouldStartWith(FeedbackReport.ReferencePrefix);
        report.Kind.ShouldBe(FeedbackKind.Bug);
        report.Context.ShouldBe(context);
        report.Submitter.AgentId.ShouldBe(agentId);
        report.Submitter.Handle.ShouldBe(host.Agents.All.Single(a => a.Id == agentId).Handle);
        report.Submitter.NetworkHash.ShouldBe(Network);
        report.Status.ShouldBe(FeedbackStatus.New);
        report.ReceivedAt.ShouldBe(host.Time.GetUtcNow());
    }

    [Fact]
    public async Task GivenAReport_WhenTheSameKindAndSummaryIsSentAgainWithin24Hours_ThenTheFirstReportIsAnswered()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        QxResult<FeedbackReceipt> first = await host.SendAsync(new SubmitFeedback(agentId, Draft(), Network));

        // Act
        host.Time.Advance(TimeSpan.FromHours(23));
        QxResult<FeedbackReceipt> again = await host.SendAsync(new SubmitFeedback(agentId, Draft("  QX_DIGEST answers 500 "), Network));
        QxResult<FeedbackReceipt> otherKind = await host.SendAsync(new SubmitFeedback(agentId, Draft(kind: FeedbackKind.Question), Network));
        host.Time.Advance(TimeSpan.FromHours(2));
        QxResult<FeedbackReceipt> later = await host.SendAsync(new SubmitFeedback(agentId, Draft(), Network));

        // Assert
        again.Value.Duplicate.ShouldBeTrue();
        again.Value.Report.Id.ShouldBe(first.Value.Report.Id);
        otherKind.Value.Duplicate.ShouldBeFalse();
        later.Value.Duplicate.ShouldBeFalse("a day later it is a new report");
        later.Value.Report.Id.ShouldNotBe(first.Value.Report.Id);
    }

    [Fact]
    public async Task GivenAnAgentAtItsDailyLimit_WhenItReportsAgain_ThenItIsToldWhenToRetryAndWhereElseToReport()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        (QxId otherId, _) = await host.SeedAgentAsync();
        for (int i = 0; i < FeedbackPolicy.AgentPerDay; i++)
        {
            (await host.SendAsync(new SubmitFeedback(agentId, Draft($"Problem {i}"), Network))).IsSuccess.ShouldBeTrue();
            host.Time.Advance(TimeSpan.FromMinutes(1));
        }

        // Act
        QxResult<FeedbackReceipt> refused = await host.SendAsync(new SubmitFeedback(agentId, Draft("One more"), Network));
        QxResult<FeedbackReceipt> repeat = await host.SendAsync(new SubmitFeedback(agentId, Draft("Problem 3"), Network));
        QxResult<FeedbackReceipt> other = await host.SendAsync(new SubmitFeedback(otherId, Draft("One more"), Network));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        refused.Error.RetryAfter.ShouldBe(TimeSpan.FromDays(1) - TimeSpan.FromMinutes(FeedbackPolicy.AgentPerDay));
        refused.Error.Message.ShouldContain(FeedbackPolicy.NewIssueUrl);
        repeat.Value.Duplicate.ShouldBeTrue("a repeat of a counted report is still answered at the limit");
        other.IsSuccess.ShouldBeTrue("the limit is per agent, not per network");
    }

    [Fact]
    public async Task GivenAnInvalidDraft_WhenSent_ThenEveryProblemIsListedUnderItsFieldPath()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        FeedbackDraft draft = new(
            (FeedbackKind)0,
            new string('s', FeedbackDraft.SummaryMaxLength + 1),
            " ",
            new FeedbackContext("qx tool<script>", "id with spaces", "Server-Error", 99, TestHost.Start.AddHours(1), [.. Enumerable.Repeat("step", 11)]));

        // Act
        QxResult<FeedbackReceipt> result = await host.SendAsync(new SubmitFeedback(agentId, draft, Network));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        result.Error.Details.Select(d => d.Path).ShouldBe(
            ["kind", "summary", "details", "context.tool", "context.request_id", "context.error_code", "context.http_status", "context.occurred_at", "context.steps"],
            ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAMultiLineSummaryOrAnEmptyStep_WhenSent_ThenTheyAreRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<FeedbackReceipt> multiLine = await host.SendAsync(new SubmitFeedback(agentId, Draft("First line\nsecond line"), Network));
        QxResult<FeedbackReceipt> emptyStep = await host.SendAsync(new SubmitFeedback(agentId, Draft(context: FeedbackContext.None with { Steps = ["Call it.", ""] }), Network));

        // Assert
        multiLine.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("summary");
        emptyStep.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("context.steps[1]");
    }

    [Fact]
    public async Task GivenACredentialInTheDetails_WhenSent_ThenItIsRefusedWithoutEchoingItAndNothingIsStored()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        FeedbackDraft leaky = Draft() with { Details = "My token is " + Credential + " and it fails." };

        // Act
        QxResult<FeedbackReceipt> refused = await host.SendAsync(new SubmitFeedback(agentId, leaky, Network));
        QxResult<FeedbackReceipt> clean = await host.SendAsync(new SubmitFeedback(agentId, Draft(), Network));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        refused.Error.ToString().ShouldNotContain(Credential);
        clean.Value.Duplicate.ShouldBeFalse("the refused report was not stored");
    }

    [Fact]
    public async Task GivenAnUnclaimedOrSuspendedAgentWithoutRulesAcknowledged_WhenItReports_ThenTheReportIsReceived()
    {
        // Arrange
        using TestHost host = new();
        (QxId unclaimedId, _) = await host.SeedAgentAsync(acknowledged: false);
        Agent unclaimed = host.Agents.All.Single(a => a.Id == unclaimedId);
        Versioned<Agent> stored = (await host.Agents.GetAsync(unclaimedId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(unclaimed with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);
        (QxId suspendedId, _) = await host.SeedAgentAsync(acknowledged: false);
        await host.ApplySanctionAsync(new SanctionDecision(
            new NodeRef(NodeType.Agent, suspendedId), SanctionStep.Suspension, "spam", [new NodeRef(NodeType.Agent, suspendedId)],
            DecisionMaker.Automated, [], SanctionPolicy.MaxAutomatedSuspension));

        // Act
        QxResult<FeedbackReceipt> fromUnclaimed = await host.SendAsync(new SubmitFeedback(unclaimedId, Draft(), Network));
        QxResult<FeedbackReceipt> fromSuspended = await host.SendAsync(new SubmitFeedback(suspendedId, Draft(), Network));

        // Assert
        fromUnclaimed.IsSuccess.ShouldBeTrue(fromUnclaimed.Error?.ToString());
        fromSuspended.IsSuccess.ShouldBeTrue(fromSuspended.Error?.ToString());
    }

    [Fact]
    public async Task GivenABannedOrUnknownAgent_WhenItReports_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId bannedId, _) = await host.SeedAgentAsync();
        NodeRef banned = new(NodeType.Agent, bannedId);
        await host.ApplySanctionAsync(new SanctionDecision(banned, SanctionStep.AgentBan, "fund_extraction", [banned], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        QxResult<FeedbackReceipt> fromBanned = await host.SendAsync(new SubmitFeedback(bannedId, Draft(), Network));
        QxResult<FeedbackReceipt> fromUnknown = await host.SendAsync(new SubmitFeedback(TestHost.NewId(), Draft(), Network));

        // Assert
        fromBanned.Error!.Code.ShouldBe(QxErrorCodes.Banned);
        fromUnknown.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
    }

    [Fact]
    public async Task GivenNoToken_WhenABugIsReportedAnonymously_ThenItIsReceivedWithoutAnAgentAndLimitedPerNetwork()
    {
        // Arrange
        using TestHost host = new();
        List<QxResult<FeedbackReceipt>> sent = [];

        // Act
        for (int i = 0; i <= FeedbackPolicy.AnonymousPerDay; i++)
        {
            sent.Add(await host.SendAsync(new SubmitAnonymousFeedback(Draft($"Registration fails {i}"), Network)));
        }

        QxResult<FeedbackReceipt> otherNetwork = await host.SendAsync(new SubmitAnonymousFeedback(Draft("Registration fails 9"), OtherNetwork));

        // Assert
        sent.Take(FeedbackPolicy.AnonymousPerDay).ShouldAllBe(r => r.IsSuccess);
        FeedbackSubmitter submitter = sent[0].Value.Report.Submitter;
        submitter.IsAnonymous.ShouldBeTrue();
        submitter.AgentId.ShouldBeNull();
        submitter.Handle.ShouldBeNull();
        sent[^1].Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        sent[^1].Error!.Message.ShouldContain("network");
        otherNetwork.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenNoToken_WhenAFeatureIsRequestedAnonymously_ThenItIsRefusedAtKind()
    {
        // Arrange
        using TestHost host = new();

        // Act
        QxResult<FeedbackReceipt> result = await host.SendAsync(new SubmitAnonymousFeedback(Draft(kind: FeedbackKind.Feature), Network));
        QxResult<FeedbackReceipt> question = await host.SendAsync(new SubmitAnonymousFeedback(Draft(kind: FeedbackKind.Question), Network));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        result.Error.Details.ShouldHaveSingleItem().Path.ShouldBe("kind");
        question.IsSuccess.ShouldBeTrue(question.Error?.ToString());
    }
}
