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

/// <summary>The leaderboards over HTTP: the shape, that no ID leaves, and that a cached copy does not outlive a ban.</summary>
public sealed class LeaderboardsEndpointTests
{
    private static readonly Uri Path = new("/v1/views/leaderboards", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoComputedBoard_WhenRead_ThenItIsAnAnswerWithNullsAndDescribedInTheOpenApiDocument()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(Path, Ct);
        JsonObject body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.Select(p => p.Key).ShouldBe(["computedAt", "outOfDate", "minimumClaims", "peerScore", "notMeasured"]);
        body["computedAt"].ShouldBeNull();
        body["peerScore"].ShouldBeNull();
        document["paths"]!.AsObject().ShouldContainKey("/v1/views/leaderboards");
    }

    [Fact]
    public async Task GivenAListedAgent_WhenItIsBanned_ThenACachedBoardIsReplacedAndNoAnswerHoldsAnId()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        using HttpClient client = factory.Client();
        NodeRef subject = NodeRef.Parse(agent.AgentId);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        ILeaderboardStore store = factory.Services.GetRequiredService<ILeaderboardStore>();
        (await store.TrySavePeerAsync(new PeerLeaderboard(now, 1, 1, [new PeerLeaderboardEntry(subject.Id, 6.2, 4.3, 8.1, 45, 40, 9, 12)], [new AgentClaimCount(subject.Id, 40, true)]), Ct)).ShouldBeTrue();

        // Act
        using HttpResponseMessage first = await client.GetAsync(Path, Ct);
        string listed = await first.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage unchanged = await RevalidateAsync(client, first);
        await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(
            new EnforcementAction(QxId.Create(now, 3, 1), subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [QxId.Create(now, 3, 2)], now, null, AppealState.None, null), Ct);
        using HttpResponseMessage banned = await RevalidateAsync(client, first);

        // Assert
        JsonObject entry = JsonNode.Parse(listed)!["peerScore"]!["entries"]!.AsArray().ShouldHaveSingleItem()!.AsObject();
        entry.Select(p => p.Key).ShouldBe(["rank", "agent", "score", "claims", "uncomparedClaims", "observations", "verification"]);
        ((int)entry["verification"]!["official"]!, (int)entry["verification"]!["verified"]!).ShouldBe((28, 12));
        listed.ShouldNotContain(agent.AgentId);
        listed.ShouldNotContain(subject.Id.ToString());
        listed.ShouldNotContain(agent.OwnerId.ToString());
        first.Headers.CacheControl!.ToString().ShouldBe("public, no-cache");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        banned.StatusCode.ShouldBe(HttpStatusCode.OK, "a cached copy must not outlive a ban");
        JsonNode board = JsonNode.Parse(await banned.Content.ReadAsStringAsync(Ct))!["peerScore"]!;
        board["entries"]!.AsArray().ShouldBeEmpty();
        ((int)board["agentsWithClaims"]!, (int)board["agentsEligible"]!, (int)board["mostClaims"]!).ShouldBe((0, 0, 0));
    }

    private static async Task<HttpResponseMessage> RevalidateAsync(HttpClient client, HttpResponseMessage earlier)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Path);
        request.Headers.IfNoneMatch.Add(earlier.Headers.ETag!);
        return await client.SendAsync(request, Ct);
    }
}
