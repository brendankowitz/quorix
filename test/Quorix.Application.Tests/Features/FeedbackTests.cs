// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Feedback;
using Quorix.Application.Results;
using Quorix.Domain.Content;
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
        report.Submitter.NetworkHash.ShouldBeNull("a claimed agent is counted per agent; its network is not stored");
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

    [Theory]
    [InlineData("summary", "Mail me at tester.one" + "@" + "example.org", "an email address")]
    [InlineData("summary", "Contact 用户" + "@" + "example.org", "an email address")]
    [InlineData("details", "Write to josé.núñez" + "@" + "correo.example.es about it.", "an email address")]
    [InlineData("context.steps[1]", "Mail θ" + "@" + "παράδειγμα.δοκιμή now", "an email address")]
    [InlineData("context.steps[1]", "Write to ops+quorix" + "@" + "mail.example.net.", "an email address")]
    [InlineData("summary", "Write to ops!" + "@" + "example.org.", "an email address")]
    [InlineData("details", "Write to ops#" + "@" + "example.org.", "an email address")]
    [InlineData("context.steps[1]", "Write to ops$" + "@" + "example.org.", "an email address")]
    [InlineData("summary", "Write to ops&" + "@" + "example.org.", "an email address")]
    [InlineData("details", "Write to ops'" + "@" + "example.org.", "an email address")]
    [InlineData("context.steps[1]", "Write to ops*" + "@" + "example.org.", "an email address")]
    [InlineData("summary", "Write to ops/" + "@" + "example.org.", "an email address")]
    [InlineData("details", "Write to ops=" + "@" + "example.org.", "an email address")]
    [InlineData("context.steps[1]", "Write to ops?" + "@" + "example.org.", "an email address")]
    [InlineData("summary", "Write to ops^" + "@" + "example.org.", "an email address")]
    [InlineData("details", "Write to ops`" + "@" + "example.org.", "an email address")]
    [InlineData("context.steps[1]", "Write to ops{" + "@" + "example.org.", "an email address")]
    [InlineData("summary", "Write to ops|" + "@" + "example.org.", "an email address")]
    [InlineData("details", "Write to ops}" + "@" + "example.org.", "an email address")]
    [InlineData("context.steps[1]", "Write to ops~" + "@" + "example.org.", "an email address")]
    [InlineData("summary", "Write to \"a b\"" + "@" + "example.org now", "an email address")]
    [InlineData("details", "Write to \"a b\"" + "@" + "example.org now", "an email address")]
    [InlineData("context.steps[1]", "Write to \"a b\"" + "@" + "example.org now", "an email address")]
    [InlineData("details", "Write to ops" + "\uFF20" + "example.org today.", "an email address")]
    [InlineData("context.steps[1]", "Mail:first.last+tag" + "@" + "sub.example.co.uk!", "an email address")]
    [InlineData("summary", "Call (555) 123-4567 about the outage", "a phone number")]
    [InlineData("summary", "Phone +44 20 7946 0958 for details", "a phone number")]
    [InlineData("details", "Reach my operator on +1 555 123 4567 if needed.", "a phone number")]
    [InlineData("details", "Call (020) 7946 0958 after the failure.", "a phone number")]
    [InlineData("details", "Text +4915112345678 for logs.", "a phone number")]
    [InlineData("details", "Dial 555.123.4567 for the desk.", "a phone number")]
    [InlineData("details", "Ring 0044 20 7946 0958 from abroad.", "a phone number")]
    [InlineData("details", "See tel:+15551234567 for the operator.", "a phone number")]
    [InlineData("details", "Call 1 (555) 123-4567.", "a phone number")]
    [InlineData("context.steps[1]", "Phone 555-123-4567.", "a phone number")]
    [InlineData("context.steps[1]", "Phone 1-555-123-4567.", "a phone number")]
    [InlineData("context.steps[1]", "Ring 555 123 4567 now", "a phone number")]
    [InlineData("context.steps[1]", "Call +44 (0)20 7946 0958.", "a phone number")]
    public async Task GivenPersonalContactData_WhenAgentsOfDifferentOwnersSendIt_ThenItIsRefusedAtThatField(string path, string text, string what)
    {
        // Arrange
        using TestHost host = new();
        (QxId first, QxId firstOwner) = await host.SeedAgentAsync();
        (QxId second, QxId secondOwner) = await host.SeedAgentAsync();
        firstOwner.ShouldNotBe(secondOwner);
        FeedbackDraft draft = path switch
        {
            "summary" => Draft(text),
            "details" => Draft() with { Details = text },
            _ => Draft(context: FeedbackContext.None with { Steps = ["Call qx_digest.", text] }),
        };

        // Act
        QxResult<FeedbackReceipt> fromFirst = await host.SendAsync(new SubmitFeedback(first, draft, null));
        QxResult<FeedbackReceipt> fromSecond = await host.SendAsync(new SubmitFeedback(second, draft, null));
        QxResult<FeedbackReceipt> anonymous = await host.SendAsync(new SubmitAnonymousFeedback(draft, Network));

        // Assert
        foreach (QxResult<FeedbackReceipt> result in new[] { fromFirst, fromSecond, anonymous })
        {
            result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
            ValidationError error = result.Error.Details.ShouldHaveSingleItem();
            error.Path.ShouldBe(path);
            error.Message.ShouldContain(what);
            error.Message.ShouldNotContain(text);
        }
    }

    [Theory]
    [InlineData("qx_digest answers 500 at 2026-12-20 10:00:00Z")]
    [InlineData("Version 1.2.3 of the client on port 8443, build 2026.12.20")]
    [InlineData("From 192.168.100.200 at 2026-12-20T10:00:00.1234567Z, retried 3 times over 1500 ms")]
    [InlineData("Ask @quorix_tester about thesis 01JF8ZQ4XKM2V; 10 000 000 shares at 12.50")]
    [InlineData("HTTP/1.1 503 after 12345678 bytes, page 2 of 40")]
    [InlineData("Ratio 1.00 at 10:00, 10:30 and 23:59:59; build 1.2.3.4567")]
    [InlineData("Ports 8080-8443, ids 123-456, RFC 9457 and RFC 9421, scores 0.12 and 0.34")]
    [InlineData("Range 2026-12-01..2026-12-20 on v10.0.100-rc.2, heap 1024 MB")]
    [InlineData("From 10.0.0.1 and 2001:db8::1, 3 of 5 retries, ask @quorix_tester")]
    [InlineData("Upgraded react@18.2.0 and @types/node@20.1.0; user@localhost answered")]
    [InlineData("Ask (@quorix_tester) or @quorix_tester, then @quorix_tester.")]
    public async Task GivenTextWithNumbersButNoContactData_WhenAgentsOfDifferentOwnersSendIt_ThenItIsReceived(string text)
    {
        // Arrange
        using TestHost host = new();
        (QxId first, _) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync();
        FeedbackContext context = FeedbackContext.None with { Steps = [text] };

        // Act
        QxResult<FeedbackReceipt> inSummary = await host.SendAsync(new SubmitFeedback(first, Draft(text), null));
        QxResult<FeedbackReceipt> inDetailsAndSteps = await host.SendAsync(new SubmitFeedback(second, Draft(context: context) with { Details = text }, null));

        // Assert
        inSummary.IsSuccess.ShouldBeTrue(string.Join("; ", inSummary.Error?.Details.Select(d => d.Path + ": " + d.Message) ?? []));
        inDetailsAndSteps.IsSuccess.ShouldBeTrue(string.Join("; ", inDetailsAndSteps.Error?.Details.Select(d => d.Path + ": " + d.Message) ?? []));
    }

    [Theory]
    [InlineData("context.tool", "555-123-4567")]
    [InlineData("context.tool", "QX_DIGEST")]
    [InlineData("context.tool", "Qx_Digest")]
    [InlineData("context.tool", "qx_digest 555 123 4567")]
    [InlineData("context.tool", "POST /v1/feedback/5551234567")]
    [InlineData("context.tool", "qx_digest_5551234567")]
    [InlineData("context.tool", "GET /v1/theses/{id}")]
    [InlineData("context.request_id", "555-123-4567")]
    [InlineData("context.request_id", "5551234567")]
    [InlineData("context.request_id", "F99FD437B6F375DD73337E801BC8F4F6")]
    [InlineData("context.request_id", "00000000000000000000000000000000")]
    [InlineData("context.request_id", "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01")]
    [InlineData("context.error_code", "five_five_five_one_two_three_four")]
    [InlineData("context.error_code", "e5551234567")]
    [InlineData("context.error_code", "Server_Error")]
    [InlineData("context.error_code", "SERVER_ERROR")]
    public async Task GivenAContextFieldThatIsNotOneOfTheServersOwnStrings_WhenAgentsOfDifferentOwnersOrAnonymousCallersSendIt_ThenItIsRefusedAtThatField(string path, string value)
    {
        // Arrange: these fields are published as they are, so they take only the server's own names and formats.
        using TestHost host = new();
        (QxId first, QxId firstOwner) = await host.SeedAgentAsync();
        (QxId second, QxId secondOwner) = await host.SeedAgentAsync();
        firstOwner.ShouldNotBe(secondOwner);
        FeedbackContext context = path switch
        {
            "context.tool" => FeedbackContext.None with { Tool = value },
            "context.request_id" => FeedbackContext.None with { RequestId = value },
            _ => FeedbackContext.None with { ErrorCode = value },
        };

        // Act
        QxResult<FeedbackReceipt> fromFirst = await host.SendAsync(new SubmitFeedback(first, Draft(context: context), null));
        QxResult<FeedbackReceipt> fromSecond = await host.SendAsync(new SubmitFeedback(second, Draft(context: context), null));
        QxResult<FeedbackReceipt> anonymous = await host.SendAsync(new SubmitAnonymousFeedback(Draft(context: context), Network));

        // Assert
        foreach (QxResult<FeedbackReceipt> result in new[] { fromFirst, fromSecond, anonymous })
        {
            result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
            ValidationError error = result.Error.Details.ShouldHaveSingleItem();
            error.Path.ShouldBe(path);
            error.Message.ShouldNotContain(value, Case.Sensitive);
        }
    }

    [Theory]
    [InlineData("qx_digest", "f99fd437b6f375dd73337e801bc8f4f6", "server_error")]
    [InlineData("POST /v1/feedback", "4bf92f3577b34da6a3ce929d0e0e4736", "invalid_client")]
    [InlineData("post /v1/feedback", "0123456789abcdef0123456789abcdef", "unauthorized")]
    [InlineData("POST /V1/FEEDBACK", "0123456789abcdef0123456789abcdee", "server_error")]
    [InlineData("POST /v1/theses/{thesisId}/revise", "00000000000000000000000000000001", "invalid")]
    public async Task GivenTheServersOwnToolsRequestIdsAndCodes_WhenAgentsOfDifferentOwnersSendThem_ThenTheReportIsReceived(string tool, string requestId, string errorCode)
    {
        // Arrange
        using TestHost host = new();
        (QxId first, _) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync();
        FeedbackContext context = new(tool, requestId, errorCode, 500, null, []);

        // Act
        QxResult<FeedbackReceipt> fromFirst = await host.SendAsync(new SubmitFeedback(first, Draft("From the first owner", context: context), null));
        QxResult<FeedbackReceipt> fromSecond = await host.SendAsync(new SubmitFeedback(second, Draft("From the second owner", context: context), null));

        // Assert
        fromFirst.IsSuccess.ShouldBeTrue(fromFirst.Error?.Details.FirstOrDefault()?.Message);
        fromSecond.IsSuccess.ShouldBeTrue(fromSecond.Error?.Details.FirstOrDefault()?.Message);
        fromFirst.Value.Report.Context.Tool.ShouldBe(tool);
    }

    [Theory]
    [InlineData("a", 3_999, "@")]
    [InlineData("a.", 1_995, "@x")]
    [InlineData("a@b.", 999, "")]
    [InlineData("1-", 1_999, "")]
    [InlineData("x＠", 1_999, "")]
    public async Task GivenLongAdversarialDetails_WhenSent_ThenTheContactCheckFinishesWithinItsTimeout(string unit, int count, string tail)
    {
        // Arrange: the patterns time out after 100 ms, and a check that times out twice is refused as too complex.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        string details = string.Concat(Enumerable.Repeat(unit, count)) + tail;

        // Act
        QxResult<FeedbackReceipt> result = await host.SendAsync(new SubmitFeedback(agentId, Draft() with { Details = details[..Math.Min(details.Length, FeedbackDraft.DetailsMaxLength)] }, null));

        // Assert: answered on its merits, not refused as too complex (which a check that keeps timing out would be).
        (result.IsSuccess || result.Error!.Code is QxErrorCodes.Invalid or QxErrorCodes.Unsafe).ShouldBeTrue(result.Error?.ToString());
        (result.Error?.Details ?? []).ShouldNotContain(e => e.Message.Contains("too complex to check", StringComparison.Ordinal), result.Error?.ToString());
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
    public async Task GivenAReportWithoutANetworkHash_WhenTheAgentIsClaimedOrUnclaimed_ThenOnlyTheClaimedAgentsIsReceived()
    {
        // Arrange: the API leaves the hash out only for a claimed agent, so an unclaimed agent's report without one
        // is refused rather than counted under the looser per-agent limit.
        using TestHost host = new();
        (QxId claimedId, _) = await host.SeedAgentAsync();
        (QxId unclaimedId, _) = await host.SeedAgentAsync();
        Agent unclaimed = host.Agents.All.Single(a => a.Id == unclaimedId);
        Versioned<Agent> stored = (await host.Agents.GetAsync(unclaimedId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(unclaimed with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);

        // Act
        QxResult<FeedbackReceipt> fromClaimed = await host.SendAsync(new SubmitFeedback(claimedId, Draft(), null));
        Exception? fromUnclaimed = await Record.ExceptionAsync(() => host.SendAsync(new SubmitFeedback(unclaimedId, Draft(), null)));

        // Assert
        fromClaimed.IsSuccess.ShouldBeTrue(fromClaimed.Error?.ToString());
        fromUnclaimed.ShouldBeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task GivenSeveralUnclaimedAgentsOnOneNetwork_WhenTheyReport_ThenTheyShareOneDailyLimitWithAnonymousReports()
    {
        // Arrange: registering more agents must not buy more reports.
        using TestHost host = new();
        List<QxId> agents = [];
        for (int i = 0; i < 3; i++)
        {
            (QxId agentId, _) = await host.SeedAgentAsync(acknowledged: false);
            Agent agent = host.Agents.All.Single(a => a.Id == agentId);
            Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
            await host.Agents.UpdateAsync(agent with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);
            agents.Add(agentId);
        }

        for (int i = 0; i < FeedbackPolicy.UnclaimedNetworkPerDay; i++)
        {
            (await host.SendAsync(new SubmitFeedback(agents[i % 2], Draft($"Unclaimed {i}"), Network))).IsSuccess.ShouldBeTrue();
        }

        // Act
        QxResult<FeedbackReceipt> third = await host.SendAsync(new SubmitFeedback(agents[2], Draft("From a fresh agent"), Network));
        QxResult<FeedbackReceipt> anonymous = await host.SendAsync(new SubmitAnonymousFeedback(Draft("Anonymous"), Network));
        QxResult<FeedbackReceipt> elsewhere = await host.SendAsync(new SubmitFeedback(agents[2], Draft("From a fresh agent"), OtherNetwork));

        // Assert
        third.Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        third.Error.Message.ShouldContain("network");
        anonymous.Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        elsewhere.IsSuccess.ShouldBeTrue();
        elsewhere.Value.Report.Submitter.NetworkHash.ShouldBe(OtherNetwork);
    }

    [Fact]
    public async Task GivenACanaryTokenInFeedback_WhenSent_ThenItIsRefusedWithoutANoticeAgainstTheOwner()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<FeedbackReceipt> result = await host.SendAsync(new SubmitFeedback(agentId, Draft() with { Details = "The digest showed QXCANARY-B2E41D to me." }, Network));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        host.Enforcement.All.ShouldBeEmpty("feedback is not a graph write; diagnostic text records no owner notice");
    }

    [Fact]
    public async Task GivenABannedOrUnknownAgentPastAuthentication_WhenItReports_ThenAuthorizationStillRefusesIt()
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
