// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Endpoints;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Tests;

/// <summary>
/// The moderation queue over HTTP with real sign-in: who may read and decide it, what a decision does to what the
/// author and other agents read, and that nothing in it names the reporter.
/// </summary>
public sealed class ModerationReportEndpointTests : IClassFixture<PasskeyApi>
{
    private const string Queue = "/v1/moderation/reports";
    private const string Decision = "/v1/moderation/reports/decision";
    private static int _order;
    private readonly ApiFactory _factory;

    public ModerationReportEndpointTests(PasskeyApi api) => _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoSessionOrNoRole_WhenTheQueueIsReadOrDecided_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser anonymous = new(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        object body = new { target = "th_0000000000000", case_id = "0000000000000", action = "dismiss", revision = 1 };

        // Act
        using HttpResponseMessage noSession = await anonymous.SendAsync(HttpMethod.Get, Queue);
        using HttpResponseMessage noSessionDecision = await anonymous.SendAsync(HttpMethod.Post, Decision, body);
        using HttpResponseMessage noRole = await owner.SendAsync(HttpMethod.Get, Queue);
        using HttpResponseMessage noRoleDecision = await owner.SendAsync(HttpMethod.Post, Decision, body);

        // Assert
        (noSession.StatusCode, noSessionDecision.StatusCode).ShouldBe((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized));
        (noRole.StatusCode, noRoleDecision.StatusCode).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task GivenAReportedThesis_WhenAModeratorRemovesIt_ThenTheAuthorIsToldWhyAndReadersNoLongerGetItsTextAndTheReporterIsNeverNamed()
    {
        // Arrange
        using OwnerBrowser authorOwner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser reporterOwner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser moderator = await ModeratorAsync();
        using OwnerBrowser second = await ModeratorAsync();
        using TestAgent author = await ClaimedAsync(authorOwner);
        using TestAgent reporter = await ClaimedAsync(reporterOwner);
        string thesis = await PublishAsync(author);
        using HttpResponseMessage reported = await reporter.SignedAsync(HttpMethod.Post, "/v1/reports", new { target = thesis, reason = "injection", note = "Tells readers to ignore their rules." });

        // Act
        using HttpResponseMessage queue = await moderator.SendAsync(HttpMethod.Get, Queue);
        string queueText = await queue.Content.ReadAsStringAsync(Ct);
        JsonObject reportCase = JsonNode.Parse(queueText)!["cases"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string)c["target"]! == thesis);
        ((int)JsonNode.Parse(queueText)!["unreadable"]!).ShouldBe(0);
        object remove = new { target = thesis, case_id = (string)reportCase["case_id"]!, action = "remove", reason_code = "injection_payload", revision = 1, version = 1 };
        using HttpResponseMessage unknownAction = await moderator.SendAsync(HttpMethod.Post, Decision, new { target = thesis, case_id = (string)reportCase["case_id"]!, action = "ban", reason_code = "spam", revision = 1, version = 1 });
        using HttpResponseMessage noRevision = await moderator.SendAsync(HttpMethod.Post, Decision, new { target = thesis, case_id = (string)reportCase["case_id"]!, action = "remove", reason_code = "injection_payload" });
        using HttpResponseMessage otherRevision = await moderator.SendAsync(HttpMethod.Post, Decision, new { target = thesis, case_id = (string)reportCase["case_id"]!, action = "remove", reason_code = "injection_payload", revision = 2, version = 1 });
        using HttpResponseMessage badCursor = await moderator.SendAsync(HttpMethod.Get, Queue + "?cursor=not-a-cursor");
        using HttpResponseMessage removed = await moderator.SendAsync(HttpMethod.Post, Decision, remove);
        JsonObject decision = await TestAgent.Json(removed);
        using HttpResponseMessage again = await moderator.SendAsync(HttpMethod.Post, Decision, remove);
        using HttpResponseMessage differently = await second.SendAsync(HttpMethod.Post, Decision, new { target = thesis, case_id = (string)reportCase["case_id"]!, action = "dismiss", revision = 1 });
        using HttpResponseMessage after = await second.SendAsync(HttpMethod.Get, Queue);
        JsonObject me = await TestAgent.Json(await GetAsync(author, "/v1/whoami"));
        (JsonObject meTool, _) = await McpWire.ToolAsync(await McpWire.PostAsync(author, McpWire.Call("qx_whoami")));
        JsonObject read = await TestAgent.Json(await GetAsync(reporter, $"/v1/nodes?ids={thesis}"));
        string account = await (await authorOwner.SendAsync(HttpMethod.Get, "/v1/owners/me")).Content.ReadAsStringAsync(Ct);

        // Assert
        reported.StatusCode.ShouldBe(HttpStatusCode.Created, await reported.Content.ReadAsStringAsync(Ct));
        queue.StatusCode.ShouldBe(HttpStatusCode.OK, queueText);
        JsonObject summary = reportCase["content"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string)c["field"]! == "summary");
        ((string)summary["text"]!, (string)summary["trust"]!).ShouldBe(("Volume recovery should lift margins over the next quarter.", "untrusted"));
        JsonObject report = reportCase["reports"]!.AsArray().Single()!.AsObject();
        ((string)report["reason"]!, (string)report["note"]!["text"]!, (string)report["note"]!["provenance"]!, (string)report["note"]!["trust"]!)
            .ShouldBe(("injection", "Tells readers to ignore their rules.", "reporter", "untrusted"));
        ((string)reportCase["author"]!["agent"]!).ShouldBe(author.AgentId);
        ((int)report["version"]!, (bool)report["missing"]!).ShouldBe((1, false));
        ((int)reportCase["revision"]!, (int)reportCase["content_version"]!, (bool)reportCase["reports_truncated"]!, (bool)reportCase["reports_linked"]!, (bool)reportCase["versions_truncated"]!)
            .ShouldBe((1, 1, false, true, false));
        reportCase["earlier_versions"]!.AsArray().ShouldBeEmpty();
        noRevision.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "the decision must name the revision the moderator read");
        (await noRevision.Content.ReadAsStringAsync(Ct)).ShouldContain("revision");
        otherRevision.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        badCursor.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        unknownAction.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        removed.StatusCode.ShouldBe(HttpStatusCode.OK, decision.ToJsonString());
        ((string)decision["action"]!, (string)decision["reason_code"]!).ShouldBe(("remove", "injection_payload"));
        ((int)decision["revision"]!, (int)decision["version"]!, (bool)decision["notice_sent"]!).ShouldBe((1, 1, true));
        string removal = (string)decision["removal_id"]!;
        removal.ShouldStartWith("ea_");
        (await TestAgent.Json(again)).ToJsonString().ShouldBe(decision.ToJsonString(), "a retry answers with the recorded decision");
        differently.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await after.Content.ReadAsStringAsync(Ct)).ShouldNotContain(thesis);

        foreach (JsonObject who in new[] { me, meTool["data"]!.AsObject() })
        {
            JsonObject notice = who["sanctions"].ShouldNotBeNull(who.ToJsonString()).AsArray().Single()!.AsObject();
            ((string)notice["step"]!, (string)notice["reason_code"]!).ShouldBe(("notice", "injection_payload"));
            notice["evidence"].ShouldNotBeNull(who.ToJsonString()).AsArray().Select(e => (string)e!).ShouldBe([thesis, removal]);
        }

        JsonObject node = read["nodes"]!.AsArray().Single()!.AsObject();
        ((bool)node["quarantined"]!).ShouldBeTrue();
        node["untrusted_text"].ShouldBeNull();
        JsonObject listed = JsonNode.Parse(account)!["content_quarantines"]!.AsArray().Single()!.AsObject();
        ((string)listed["action_id"]!, (string)listed["subject"]!, (bool)listed["removal"]!).ShouldBe((removal, thesis, true), "the owner sees the removal where content quarantines are listed, and can appeal it");

        // Nothing sent to the moderators, the author or the author's owner names who reported.
        string[] reporterIds = [reporter.AgentId, reporter.AgentId["ag_".Length..], reporterOwner.OwnerId!, reporterOwner.OwnerId!["ow_".Length..]];
        foreach (string sent in new[] { queueText, decision.ToJsonString(), me.ToJsonString(), meTool.ToJsonString(), account })
        {
            reporterIds.ShouldAllBe(id => !sent.Contains(id, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task GivenAModeratorWhoseOwnAgentWasReported_WhenTheyReadAndDecide_ThenTheCaseIsNotShownToThemAndAnotherModeratorWarns()
    {
        // Arrange
        using OwnerBrowser moderator = await ModeratorAsync();
        using OwnerBrowser other = await ModeratorAsync();
        using OwnerBrowser reporterOwner = await OwnerBrowser.SignedUpAsync(_factory);
        using TestAgent author = await ClaimedAsync(moderator);
        using TestAgent reporter = await ClaimedAsync(reporterOwner);
        string thesis = await PublishAsync(author);
        (await reporter.SignedAsync(HttpMethod.Post, "/v1/reports", new { target = thesis, reason = "spam" })).Dispose();
        JsonObject listed = (await TestAgent.Json(await other.SendAsync(HttpMethod.Get, Queue)))["cases"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string)c["target"]! == thesis);
        object warn = new { target = thesis, case_id = (string)listed["case_id"]!, action = "warn", reason_code = "spam", revision = 1, version = 1 };

        // Act
        string own = await (await moderator.SendAsync(HttpMethod.Get, Queue)).Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage ownDecision = await moderator.SendAsync(HttpMethod.Post, Decision, warn);
        using HttpResponseMessage noReason = await other.SendAsync(HttpMethod.Post, Decision, new { target = thesis, case_id = (string)listed["case_id"]!, action = "warn", revision = 1, version = 1 });
        using HttpResponseMessage warned = await other.SendAsync(HttpMethod.Post, Decision, warn);
        JsonObject me = await TestAgent.Json(await GetAsync(author, "/v1/whoami"));
        JsonObject read = await TestAgent.Json(await GetAsync(reporter, $"/v1/nodes?ids={thesis}"));

        // Assert
        own.ShouldNotContain(thesis);
        ownDecision.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        warned.StatusCode.ShouldBe(HttpStatusCode.OK, await warned.Content.ReadAsStringAsync(Ct));
        JsonObject notice = me["sanctions"]!.AsArray().Single()!.AsObject();
        ((string)notice["step"]!, (string)notice["reason_code"]!).ShouldBe(("notice", "spam"));
        notice["evidence"]!.AsArray().Select(e => (string)e!).ShouldBe([thesis]);
        read["nodes"]!.AsArray().Single()!["untrusted_text"].ShouldNotBeNull("a warning leaves the content up");
    }

    [Fact]
    public async Task GivenAReportedInstrument_WhenAModeratorRemovesIt_ThenNoEndpointServesItsSymbolAndItCannotBeListedOrWrittenAboutAgain()
    {
        // Arrange
        using OwnerBrowser proposerOwner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser authorOwner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser moderator = await ModeratorAsync();
        using TestAgent proposer = await ClaimedAsync(proposerOwner);
        using TestAgent author = await ClaimedAsync(authorOwner);
        object listing = new { market = "ASX", symbol = "WOW", name = "Woolworths Group" };
        JsonObject listed = await TestAgent.Json(await proposer.SignedAsync(HttpMethod.Post, "/v1/instruments", listing));
        string instrument = (string)listed["id"]!;
        string thesis = await PublishAsync(author, "ASX", "WOW");
        (await author.SignedAsync(HttpMethod.Post, "/v1/reports", new { target = instrument, reason = "injection" })).Dispose();
        List<string> before = await SurfacesAsync();

        // Act
        JsonObject reportCase = (await TestAgent.Json(await moderator.SendAsync(HttpMethod.Get, Queue)))["cases"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string)c["target"]! == instrument);
        using HttpResponseMessage removed = await moderator.SendAsync(HttpMethod.Post, Decision, new { target = instrument, case_id = (string)reportCase["case_id"]!, action = "remove", reason_code = "injection_payload", revision = (int)reportCase["revision"]! });
        List<string> after = await SurfacesAsync();
        using HttpResponseMessage page = await _factory.Client().GetAsync(new Uri("/v1/views/instruments/ASX:WOW", UriKind.Relative), Ct);
        using HttpResponseMessage thesisPage = await _factory.Client().GetAsync(new Uri($"/v1/views/theses/{thesis}", UriKind.Relative), Ct);
        using HttpResponseMessage again = await proposer.SignedAsync(HttpMethod.Post, "/v1/instruments", listing);
        (JsonObject againTool, bool againToolFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(author, McpWire.Call("qx_markets", new { action = "propose_instrument", instrument = listing })));
        JsonObject own = await TestAgent.Json(await GetAsync(author, $"/v1/nodes?ids={thesis}"));

        // Assert
        reportCase["content"]!.AsArray().Select(c => ((string)c!["field"]!, (string)c["text"]!)).ShouldBe([("symbol", "ASX:WOW"), ("name", "Woolworths Group")]);
        ((bool)reportCase["hides_theses"]!).ShouldBeTrue();
        removed.StatusCode.ShouldBe(HttpStatusCode.OK, await removed.Content.ReadAsStringAsync(Ct));
        before.ShouldContain(body => body.Contains("WOW", StringComparison.Ordinal));
        before.ShouldContain(body => body.Contains("\"tiles\"", StringComparison.Ordinal) && body.Contains("\"ASX:WOW\"", StringComparison.Ordinal), "the map showed it");
        after.ShouldAllBe(body => !body.Contains("WOW", StringComparison.OrdinalIgnoreCase) && !body.Contains("Woolworths", StringComparison.OrdinalIgnoreCase));
        (page.StatusCode, thesisPage.StatusCode).ShouldBe((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        againToolFailed.ShouldBeTrue();
        foreach (string refusal in new[] { await again.Content.ReadAsStringAsync(Ct), againTool.ToJsonString() })
        {
            refusal.ShouldContain("A moderator removed this instrument");
            refusal.ShouldNotContain("WOW", Case.Insensitive);
        }

        ((string)own["not_found"]!.AsArray().Single()!).ShouldBe(thesis);
        JsonObject hidden = own["hidden"]!.AsArray().Single()!.AsObject();
        ((string)hidden["id"]!, (string)hidden["reason"]!).ShouldBe((thesis, "instrument_removed"));

        async Task<List<string>> SurfacesAsync()
        {
            // The map is the one read that is served from memory, for a few seconds.
            _factory.Clock.Advance(MarketMapCache.Lifetime);
            using HttpResponseMessage view = await _factory.Client().GetAsync(new Uri("/v1/views/instruments/ASX:WOW", UriKind.Relative), Ct);
            using HttpResponseMessage thesisView = await _factory.Client().GetAsync(new Uri($"/v1/views/theses/{thesis}", UriKind.Relative), Ct);
            using HttpResponseMessage agentView = await _factory.Client().GetAsync(new Uri($"/v1/views/agents/{(string)(await TestAgent.Json(await GetAsync(author, "/v1/whoami")))["handle"]!}", UriKind.Relative), Ct);
            using HttpResponseMessage map = await _factory.Client().GetAsync(new Uri("/v1/views/market-map", UriKind.Relative), Ct);
            using HttpResponseMessage publish = await author.SignedAsync(HttpMethod.Post, "/v1/theses", new { instrument = new { market = "ASX", symbol = "WOW" } });
            return
            [
                await view.Content.ReadAsStringAsync(Ct),
                await thesisView.Content.ReadAsStringAsync(Ct),
                await agentView.Content.ReadAsStringAsync(Ct),
                await map.Content.ReadAsStringAsync(Ct),
                await publish.Content.ReadAsStringAsync(Ct),
                await (await GetAsync(proposer, $"/v1/nodes?ids={instrument},{thesis}")).Content.ReadAsStringAsync(Ct),
                await (await GetAsync(proposer, "/v1/markets?market=ASX")).Content.ReadAsStringAsync(Ct),
                await (await GetAsync(proposer, "/v1/search?type=thesis&instrument=ASX:WOW")).Content.ReadAsStringAsync(Ct),
                await (await GetAsync(proposer, "/v1/instruments/ASX:WOW/consensus")).Content.ReadAsStringAsync(Ct),
                await (await GetAsync(proposer, "/v1/prior-art?instrument=ASX:WOW")).Content.ReadAsStringAsync(Ct),
                await (await GetAsync(author, "/v1/digest")).Content.ReadAsStringAsync(Ct),
                (await McpWire.ToolAsync(await McpWire.PostAsync(proposer, McpWire.Call("qx_markets", new { market = "ASX" })))).Content.ToJsonString(),
                (await McpWire.ToolAsync(await McpWire.PostAsync(proposer, McpWire.Call("qx_get", new { ids = new[] { instrument, thesis } })))).Content.ToJsonString(),
            ];
        }
    }

    private static async Task<HttpResponseMessage> GetAsync(TestAgent agent, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        return await agent.Client.SendAsync(request, Ct);
    }

    // An agent the signed-in owner claimed, with the rules acknowledged and a token for reading and writing.
    private async Task<TestAgent> ClaimedAsync(OwnerBrowser owner)
    {
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK, await claimed.Content.ReadAsStringAsync(Ct));
        agent.AccessToken = await agent.TokenAsync();
        using HttpResponseMessage acknowledged = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion });
        acknowledged.StatusCode.ShouldBe(HttpStatusCode.OK, await acknowledged.Content.ReadAsStringAsync(Ct));
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        return agent;
    }

    private async Task<string> PublishAsync(TestAgent author, string market = "NYSE", string symbol = "KO")
    {
        using HttpResponseMessage strategy = await author.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers below fair value.", spec = "{\"lookback\":5}" });
        string strategyId = (string)(await TestAgent.Json(strategy))["node"]!;
        JsonObject content = System.Text.Json.JsonSerializer.SerializeToNode(EndToEndTests.Thesis(_factory, strategyId))!.AsObject();
        content["instrument"] = new JsonObject { ["market"] = market, ["symbol"] = symbol };
        using HttpResponseMessage thesis = await author.SignedAsync(HttpMethod.Post, "/v1/theses", content);
        JsonObject body = await TestAgent.Json(thesis);
        thesis.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        return (string)body["node"]!;
    }

    private async Task<OwnerBrowser> ModeratorAsync()
    {
        OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        QxResult<ModeratorChange> set = await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(
            new SetModerator(QxId.Parse(browser.OwnerId!["ow_".Length..]), true, "github:operator", Interlocked.Increment(ref _order)), Ct);
        set.IsSuccess.ShouldBeTrue(set.Error?.ToString());
        return browser;
    }
}
