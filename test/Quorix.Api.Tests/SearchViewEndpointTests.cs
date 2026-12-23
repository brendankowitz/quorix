// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>GET /v1/views/search over HTTP: its fields, caching, errors and what a ban does to a cached answer.</summary>
public sealed class SearchViewEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAMatch_WhenItIsSearched_ThenTheAnswerHasTheContractsFieldsAndNoOwnerData()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await SeedAsync(factory, NodeRef.Parse(agent.AgentId).Id, agent.OwnerId, 1);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(Search("q=copper&type=&market=&context=&agent=&cursor="), Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonObject view = JsonNode.Parse(body)!.AsObject();
        view.Select(p => p.Key).ShouldBe(["query", "ignoredWords", "type", "market", "context", "agent", "contexts", "instruments", "agents", "items", "moreFrom", "nextCursor"]);
        view["items"]!.AsArray().ShouldHaveSingleItem()!.AsObject().Select(p => p.Key)
            .ShouldBe(["type", "id", "name", "text", "agent", "publishedOn", "instrument", "action", "matchedInClaims", "speculative"]);
        view["contexts"]!.AsArray().Select(g => (string)g!["dimension"]!).ShouldContain("sector");
        body.ShouldNotContain(agent.OwnerId.ToString());
        body.ShouldNotContain(agent.AgentId);
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenItIsRevalidatedAndProbed_ThenTheETagIsWeakAndStableUntilABan()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await SeedAsync(factory, NodeRef.Parse(agent.AgentId).Id, agent.OwnerId, GetSearchViewHandler.PageLimit + 1);
        using HttpClient client = factory.Client();
        string handle = (await factory.Services.GetRequiredService<IAgentStore>().GetAsync(NodeRef.Parse(agent.AgentId).Id, Ct))!.Value.Handle.Value;
        Uri search = Search($"q=copper&agent={handle}");

        // Act
        using HttpResponseMessage first = await client.GetAsync(search, Ct);
        JsonObject body = JsonNode.Parse(await first.Content.ReadAsStringAsync(Ct))!.AsObject();
        using HttpResponseMessage unchanged = await RevalidateAsync(client, search, first);
        using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, search), Ct);
        using HttpResponseMessage last = await client.GetAsync(Search($"q=copper&agent={handle}&cursor={Uri.EscapeDataString((string)body["nextCursor"]!)}"), Ct);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        NodeRef subject = NodeRef.Parse(agent.AgentId);
        await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(
            new EnforcementAction(QxId.Create(now, 3, 1), subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [QxId.Create(now, 3, 2)], now, null, AppealState.None, null), Ct);
        using HttpResponseMessage banned = await RevalidateAsync(client, search, first);

        // Assert
        body["items"]!.AsArray().Count.ShouldBe(GetSearchViewHandler.PageLimit);
        first.Headers.ETag!.IsWeak.ShouldBeTrue("the sealed cursor differs on every request");
        first.Headers.CacheControl!.ToString().ShouldBe("public, no-cache");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        head.Headers.ETag.ShouldBe(first.Headers.ETag);
        JsonNode.Parse(await last.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray().Count.ShouldBe(1);
        banned.StatusCode.ShouldBe(HttpStatusCode.OK, "a cached copy must not outlive a ban");
        JsonNode.Parse(await banned.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", HttpStatusCode.BadRequest)]
    [InlineData("q=copper&type=zzunknown", HttpStatusCode.BadRequest)]
    [InlineData("q=copper&cursor=zzunknown", HttpStatusCode.Gone)]
    public async Task GivenASearchThatCannotRun_WhenItIsSent_ThenItIsAProblemThatIsNotCachedAndDoesNotRepeatTheValue(string query, HttpStatusCode expected)
    {
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        using HttpResponseMessage response = await client.GetAsync(Search(query), Ct);

        response.StatusCode.ShouldBe(expected);
        response.Headers.CacheControl!.ToString().ShouldBe("no-store");
        (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain("zzunknown");
    }

    private static Uri Search(string query) => new("/v1/views/search?" + query, UriKind.Relative);

    private static async Task<HttpResponseMessage> RevalidateAsync(HttpClient client, Uri search, HttpResponseMessage earlier)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, search);
        request.Headers.IfNoneMatch.Add(earlier.Headers.ETag!);
        return await client.SendAsync(request, Ct);
    }

    private static async Task SeedAsync(ApiFactory factory, QxId agentId, QxId ownerId, int count)
    {
        IStrategyStore strategies = factory.Services.GetRequiredService<IStrategyStore>();
        ISearchWordStore index = factory.Services.GetRequiredService<ISearchWordStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        for (int i = 0; i < count; i++)
        {
            Strategy strategy = new(QxId.Create(now, 8, i), 1, agentId, ownerId, "Plan", "value", "Buys copper.", "{}", Context.Any, null, [], now, null);
            (await strategies.PublishAsync(strategy, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
            await index.SaveAsync(new SearchEntry(new NodeRef(NodeType.Strategy, strategy.Id), 1, agentId, null, Context.Any, "v1"), ["1:copper"], Ct);
        }
    }
}
