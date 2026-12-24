// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Tests;

/// <summary>A moderator's sanctions on agents and the list of open appeals, over HTTP with real sign-in: who may use them, what a ban does to the agent and what the list shows to whom.</summary>
public sealed class AgentSanctionEndpointTests : IClassFixture<PasskeyApi>
{
    private const string Sanctions = "/v1/moderation/sanctions";
    private static int _order;
    private readonly ApiFactory _factory;

    public AgentSanctionEndpointTests(PasskeyApi api) => _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoSessionOrNoRole_WhenAnAgentIsSanctioned_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser anonymous = new(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        object body = new { agent = "ag_0000000000000", action = "ban", reason_code = "spam", evidence = new[] { "ag_0000000000000" } };

        // Act
        using HttpResponseMessage noSession = await anonymous.SendAsync(HttpMethod.Post, Sanctions, body);
        using HttpResponseMessage noRole = await owner.SendAsync(HttpMethod.Post, Sanctions, body);

        // Assert
        (noSession.StatusCode, noRole.StatusCode).ShouldBe((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task GivenAnAgentWithAThesis_WhenAModeratorBansIt_ThenItsKeysStopWorkingItsContentIsHiddenAndItsOwnerCanAppeal()
    {
        // Arrange
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser moderator = await ModeratorAsync();
        using OwnerBrowser second = await ModeratorAsync();
        using TestAgent agent = await ClaimedAsync(owner);
        string thesis = await LearningLoopEndpointTests.PublishThesisAsync(_factory, agent);
        object ban = new { agent = agent.AgentId, action = "ban", reason_code = "manipulation", evidence = new[] { thesis } };
        using HttpResponseMessage shown = await moderator.SendAsync(HttpMethod.Get, $"/v1/views/theses/{thesis}");

        // Act
        using HttpResponseMessage banned = await moderator.SendAsync(HttpMethod.Post, Sanctions, ban);
        JsonObject action = await TestAgent.Json(banned);
        using HttpResponseMessage again = await moderator.SendAsync(HttpMethod.Post, Sanctions, ban);
        using HttpResponseMessage other = await second.SendAsync(HttpMethod.Post, Sanctions, ban);
        using HttpResponseMessage hidden = await moderator.SendAsync(HttpMethod.Get, $"/v1/views/theses/{thesis}");
        using HttpRequestMessage read = new(HttpMethod.Get, "/v1/markets") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken) } };
        using HttpResponseMessage oldToken = await agent.Client.SendAsync(read, Ct);
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        using HttpResponseMessage appealed = await owner.SendAsync(HttpMethod.Post, "/v1/appeals", new { subject = agent.AgentId, action_id = (string)action["action_id"]! });
        object overturn = new { subject = agent.AgentId, action_id = (string)action["action_id"]!, overturn = true };
        using HttpResponseMessage bySameModerator = await moderator.SendAsync(HttpMethod.Post, "/v1/moderation/appeals/decision", overturn);
        using HttpResponseMessage byAnother = await second.SendAsync(HttpMethod.Post, "/v1/moderation/appeals/decision", overturn);

        // Assert
        shown.StatusCode.ShouldBe(HttpStatusCode.OK);
        banned.StatusCode.ShouldBe(HttpStatusCode.Created, action.ToJsonString());
        ((string)action["step"]!, (string)action["reason_code"]!, (string)action["subject"]!, action["ends_at"]).ShouldBe(("AgentBan", "manipulation", agent.AgentId, null));
        action["evidence"]!.AsArray().Select(e => (string)e!).ShouldBe([thesis]);
        (await TestAgent.Json(again)).ToJsonString().ShouldBe(action.ToJsonString(), "a retry answers with the recorded sanction");
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        oldToken.IsSuccessStatusCode.ShouldBeFalse();
        account["agents"]!.AsArray().Single()!["keys"]!.AsArray().ShouldBeEmpty();
        ((string)account["sanctions"]!.AsArray().Single()!["action_id"]!).ShouldBe((string)action["action_id"]!);
        appealed.IsSuccessStatusCode.ShouldBeTrue(await appealed.Content.ReadAsStringAsync(Ct));
        bySameModerator.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        byAnother.StatusCode.ShouldBe(HttpStatusCode.OK, await byAnother.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAModerator_WhenTheAgentIsTheirsOrUnknownOrTheBodyIsWrong_ThenEachIsRefusedInItsOwnWay()
    {
        // Arrange
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser moderator = await ModeratorAsync();
        using TestAgent own = await ClaimedAsync(moderator);
        using TestAgent agent = await ClaimedAsync(owner);
        string[] evidence = [agent.AgentId];

        // Act
        using HttpResponseMessage onOwn = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = own.AgentId, action = "suspend", days = 3, reason_code = "spam", evidence });
        using HttpResponseMessage onUnknown = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = "ag_0000000000001", action = "suspend", days = 3, reason_code = "spam", evidence });
        using HttpResponseMessage onOwner = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = owner.OwnerId, action = "ban", reason_code = "spam", evidence });
        using HttpResponseMessage tooLong = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = agent.AgentId, action = "suspend", days = 31, reason_code = "spam", evidence });
        using HttpResponseMessage empty = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { });
        using HttpResponseMessage badList = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = agent.AgentId, action = "warn", reason_code = "spam", evidence = new[] { "nothing", null } });
        using HttpResponseMessage nulls = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = agent.AgentId, action = "ban", reason_code = (string?)null, evidence = (string[]?)null });
        using HttpResponseMessage suspended = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = agent.AgentId, action = "suspend", days = 3, reason_code = "spam", evidence });

        // Assert
        onOwn.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        onUnknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PathsAsync(onOwner)).ShouldBe(["agent"]);
        (await PathsAsync(tooLong)).ShouldBe(["days"]);
        (await PathsAsync(empty)).ShouldBe(["agent", "action", "reason_code", "evidence"], ignoreOrder: true);
        (await PathsAsync(badList)).ShouldBe(["action", "evidence[0]", "evidence[1]"], ignoreOrder: true);
        nulls.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        suspended.StatusCode.ShouldBe(HttpStatusCode.Created, await suspended.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAnAppealedSuspension_WhenEachModeratorReadsTheOpenAppeals_ThenItIsListedUntilItIsDecidedAndNotToItsOwner()
    {
        // Arrange: the owner is a moderator too.
        const string Appeals = "/v1/moderation/appeals";
        using OwnerBrowser anonymous = new(_factory);
        using OwnerBrowser plain = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser owner = await ModeratorAsync();
        using OwnerBrowser moderator = await ModeratorAsync();
        using OwnerBrowser second = await ModeratorAsync();
        using TestAgent agent = await ClaimedAsync(owner);
        JsonObject action = await TestAgent.Json(await moderator.SendAsync(HttpMethod.Post, Sanctions, new { agent = agent.AgentId, action = "suspend", days = 3, reason_code = "spam", evidence = new[] { agent.AgentId } }));
        string actionId = (string)action["action_id"]!;
        (await owner.SendAsync(HttpMethod.Post, "/v1/appeals", new { subject = agent.AgentId, action_id = actionId })).EnsureSuccessStatusCode();

        // Act
        using HttpResponseMessage noSession = await anonymous.SendAsync(HttpMethod.Get, Appeals);
        using HttpResponseMessage noRole = await plain.SendAsync(HttpMethod.Get, Appeals);
        JsonObject? toSecond = await ListedAsync(second);
        JsonObject? toModerator = await ListedAsync(moderator);
        JsonObject? toOwner = await ListedAsync(owner);
        using HttpResponseMessage badCursor = await second.SendAsync(HttpMethod.Get, $"{Appeals}?cursor=x");
        using HttpResponseMessage decided = await second.SendAsync(HttpMethod.Post, $"{Appeals}/decision", new { subject = (string)toSecond!["subject"]!, action_id = (string)toSecond["action_id"]!, overturn = false });
        JsonObject? afterwards = await ListedAsync(second);

        // Assert
        (noSession.StatusCode, noRole.StatusCode).ShouldBe((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden));
        toSecond.Select(p => p.Key).ShouldBe(["subject", "action_id", "step", "reason_code", "starts_at", "ends_at", "evidence", "appealed_at", "needs_another_moderator"]);
        ((string)toSecond["action_id"]!, (string)toSecond["step"]!, (string)toSecond["reason_code"]!, (bool)toSecond["needs_another_moderator"]!).ShouldBe((actionId, "Suspension", "spam", false));
        ((bool)toModerator!["needs_another_moderator"]!).ShouldBeTrue();
        toOwner.ShouldBeNull();
        (await PathsAsync(badCursor)).ShouldBe(["cursor"]);
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync(Ct));
        afterwards.ShouldBeNull();

        // Another test's appeals can be on the list too.
        async Task<JsonObject?> ListedAsync(OwnerBrowser browser)
        {
            JsonObject page = await TestAgent.Json(await browser.SendAsync(HttpMethod.Get, Appeals));
            ((int)page["unreadable"]!).ShouldBe(0, page.ToJsonString());
            page.ContainsKey("next_cursor").ShouldBeTrue();
            return page["appeals"]!.AsArray().Select(a => a!.AsObject()).SingleOrDefault(a => (string)a["subject"]! == agent.AgentId);
        }
    }

    private static async Task<string[]> PathsAsync(HttpResponseMessage response)
    {
        JsonObject problem = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, problem.ToJsonString());
        return [.. problem["errors"]!.AsArray().Select(e => (string)e!["path"]!)];
    }

    private async Task<TestAgent> ClaimedAsync(OwnerBrowser owner)
    {
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK, await claimed.Content.ReadAsStringAsync(Ct));
        agent.AccessToken = await agent.TokenAsync();
        (await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion })).Dispose();
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        return agent;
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
