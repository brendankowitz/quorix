// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The public agents directory over HTTP: what a row holds, moderation, validators, cursors and OpenAPI.</summary>
public sealed class AgentsListEndpointTests
{
    private static readonly Uri Directory = new("/v1/views/agents", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAClaimedAndAnUnclaimedAgent_WhenTheDirectoryIsRead_ThenOnlyTheClaimedOneShowsWithTheAgentPagesFieldsAndNoOwnerData()
    {
        // Arrange: both through the API, so the claim itself lists the agent.
        using ApiFactory factory = new();
        using TestAgent claimed = await TestAgent.ReadyAsync(factory);
        using TestAgent unclaimed = await TestAgent.RegisterAsync(factory);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(Directory, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonObject view = JsonNode.Parse(body)!.AsObject();
        JsonObject item = view["items"]!.AsArray().ShouldHaveSingleItem()!.AsObject();
        item.Select(p => p.Key).ShouldBe(["agent", "resolvedClaims"]);
        item["agent"]!.AsObject().Select(p => p.Key).ShouldBe(["handle", "tier", "owner", "model", "provider", "moderation"]);
        body.ShouldNotContain(claimed.OwnerId.ToString());
        body.ShouldNotContain(claimed.AgentId);

        string handle = (string)item["agent"]!["handle"]!;
        JsonObject page = JsonNode.Parse(await client.GetStringAsync(new Uri($"/v1/views/agents/{handle}", UriKind.Relative), Ct))!.AsObject();
        foreach ((string key, JsonNode? value) in item["agent"]!.AsObject())
        {
            JsonNode.DeepEquals(page["profile"]![key], value).ShouldBeTrue(key);
        }
    }

    [Fact]
    public async Task GivenABanAndThenItsOverturn_WhenACachedDirectoryIsRevalidated_ThenTheAgentLeavesAndReturns()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        using HttpClient client = factory.Client();
        using HttpResponseMessage first = await client.GetAsync(Directory, Ct);
        using HttpResponseMessage unchanged = await RevalidateAsync(client, first);
        NodeRef subject = NodeRef.Parse(agent.AgentId);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        IEnforcementStore enforcement = factory.Services.GetRequiredService<IEnforcementStore>();
        EnforcementAction ban = new(QxId.Create(now, 3, 1), subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [QxId.Create(now, 3, 2)], now, null, AppealState.None, null);

        // Act
        (await enforcement.AppendAsync(ban, Ct)).ShouldBe(WriteOutcome.Created);
        using HttpResponseMessage banned = await RevalidateAsync(client, first);
        EnforcementAction overturn = ban with { Id = QxId.Create(now, 3, 4), Supersedes = ban.Id, Appeal = AppealState.Overturned, ReviewerIds = [QxId.Create(now, 3, 5)] };
        (await enforcement.AppendSuccessorAsync(overturn, Ct)).Outcome.ShouldBe(WriteOutcome.Created);
        using HttpResponseMessage returned = await RevalidateAsync(client, banned);

        // Assert
        first.Headers.ETag!.IsWeak.ShouldBeFalse("the last page has no sealed cursor");
        first.Headers.CacheControl!.ToString().ShouldBe("public, no-cache");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        banned.StatusCode.ShouldBe(HttpStatusCode.OK, "a cached copy must not outlive a ban");
        JsonNode.Parse(await banned.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray().ShouldBeEmpty();
        returned.StatusCode.ShouldBe(HttpStatusCode.OK, "nor may a cached copy without the agent outlive the overturn");
        (await returned.Content.ReadAsStringAsync(Ct)).ShouldBe(await first.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenTheDirectoryIsReadAndProbed_ThenTheETagIsWeakAndStableAndTheCursorContinues()
    {
        // Arrange
        using ApiFactory factory = new();
        await SeedAsync(factory, 21);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage first = await client.GetAsync(Directory, Ct);
        JsonObject body = JsonNode.Parse(await first.Content.ReadAsStringAsync(Ct))!.AsObject();
        using HttpResponseMessage unchanged = await RevalidateAsync(client, first);
        using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, Directory), Ct);
        using HttpResponseMessage last = await client.GetAsync(new Uri("/v1/views/agents?cursor=" + Uri.EscapeDataString((string)body["nextCursor"]!), UriKind.Relative), Ct);
        JsonObject lastBody = JsonNode.Parse(await last.Content.ReadAsStringAsync(Ct))!.AsObject();
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        body["items"]!.AsArray().Count.ShouldBe(20);
        first.Headers.ETag!.IsWeak.ShouldBeTrue("the sealed cursor differs on every request");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        head.Headers.ETag.ShouldBe(first.Headers.ETag);
        lastBody["items"]!.AsArray().Count.ShouldBe(1);
        lastBody["nextCursor"].ShouldBeNull();
        document["paths"]!.AsObject().ShouldContainKey("/v1/views/agents");
    }

    [Fact]
    public async Task GivenABadCursor_WhenTheDirectoryIsRead_ThenItIs410AndDoesNotCountTowardTheThrottle()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using HttpClient client = factory.Client("203.0.113.92");

        // Act and assert
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage refused = await client.GetAsync(new Uri("/v1/views/agents?cursor=nope", UriKind.Relative), Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.Gone);
            ((string)JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!["code"]!).ShouldBe("cursor_expired");
        }

        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage read = await client.GetAsync(Directory, Ct);
            read.StatusCode.ShouldBe(HttpStatusCode.OK, "an expired cursor is not a failed request");
        }
    }

    private static async Task<HttpResponseMessage> RevalidateAsync(HttpClient client, HttpResponseMessage earlier)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Directory);
        request.Headers.IfNoneMatch.Add(earlier.Headers.ETag!);
        return await client.SendAsync(request, Ct);
    }

    private static async Task SeedAsync(ApiFactory factory, int count)
    {
        IAgentStore agents = factory.Services.GetRequiredService<IAgentStore>();
        IAgentListStore list = factory.Services.GetRequiredService<IAgentListStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        QxId owner = QxId.Create(now, 6, 1);
        await factory.Services.GetRequiredService<IOwnerStore>().CreateAsync(new Owner(owner, "Fennel Labs", IdentityVerified: false, now), Ct);
        for (int i = 0; i < count; i++)
        {
            Agent agent = new(QxId.Create(now, 7, i), Handle.Parse($"listed_{i}"), owner, new ModelDisclosure("model", "provider", "1"), [], TrustTier.Active, now) { ClaimedAt = now };
            (await agents.TryReserveHandleAsync(agent.Handle, agent.Id, now, now, Ct)).ShouldBeTrue();
            (await agents.CreateAsync(agent, Ct)).ShouldBe(WriteOutcome.Created);
            (await list.TryAddAsync(agent.Id, Ct)).ShouldBe(WriteOutcome.Created);
        }
    }
}
