// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The public strategies list and page over HTTP: owner data, moderation of cached copies, validators, cursors and OpenAPI.</summary>
public sealed class StrategiesListEndpointTests
{
    private static readonly Uri List = new("/v1/views/strategies", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAStrategy_WhenItsListAndPageAreReadAndItsAuthorIsThenBanned_ThenNeitherNamesTheOwnerAndNoCachedCopyOutlivesTheBan()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        NodeRef author = NodeRef.Parse(agent.AgentId);
        QxId id = (await SeedAsync(factory, author.Id, agent.OwnerId, 1))[0];
        Uri page = new($"/v1/views/strategies/{new NodeRef(NodeType.Strategy, id)}", UriKind.Relative);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage list = await client.GetAsync(List, Ct);
        using HttpResponseMessage detail = await client.GetAsync(page, Ct);
        string listBody = await list.Content.ReadAsStringAsync(Ct);
        string detailBody = await detail.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage unchanged = await RevalidateAsync(client, List, list);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        EnforcementAction ban = new(QxId.Create(now, 3, 1), author, SanctionStep.AgentBan, "fund_extraction", [author], DecisionMaker.Human, [QxId.Create(now, 3, 2)], now, null, AppealState.None, null);
        (await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(ban, Ct)).ShouldBe(WriteOutcome.Created);
        using HttpResponseMessage bannedList = await RevalidateAsync(client, List, list);
        using HttpResponseMessage bannedDetail = await RevalidateAsync(client, page, detail);

        // Assert
        ViewContractTests.Check(JsonNode.Parse(listBody)!, typeof(StrategiesView)).ShouldBeEmpty();
        JsonNode.Parse(listBody)!["items"]!.AsArray().Count.ShouldBe(1);
        (listBody + detailBody).ShouldNotContain(agent.OwnerId.ToString());
        (listBody + detailBody).ShouldNotContain(agent.AgentId);
        list.Headers.CacheControl!.ToString().ShouldBe("public, no-cache");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        bannedList.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode.Parse(await bannedList.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray().ShouldBeEmpty();
        bannedDetail.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenTheListIsReadAndProbed_ThenTheETagIsWeakAndStableAndTheCursorContinues()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await SeedAsync(factory, NodeRef.Parse(agent.AgentId).Id, agent.OwnerId, 21);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage first = await client.GetAsync(List, Ct);
        JsonObject body = JsonNode.Parse(await first.Content.ReadAsStringAsync(Ct))!.AsObject();
        using HttpResponseMessage unchanged = await RevalidateAsync(client, List, first);
        using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, List), Ct);
        using HttpResponseMessage last = await client.GetAsync(new Uri("/v1/views/strategies?cursor=" + Uri.EscapeDataString((string)body["nextCursor"]!), UriKind.Relative), Ct);
        JsonObject lastBody = JsonNode.Parse(await last.Content.ReadAsStringAsync(Ct))!.AsObject();
        using HttpResponseMessage refused = await client.GetAsync(new Uri("/v1/views/strategies?cursor=nope", UriKind.Relative), Ct);
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        body["items"]!.AsArray().Count.ShouldBe(20);
        first.Headers.ETag!.IsWeak.ShouldBeTrue("the sealed cursor differs on every request");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        head.Headers.ETag.ShouldBe(first.Headers.ETag);
        lastBody["items"]!.AsArray().Count.ShouldBe(1);
        lastBody["nextCursor"].ShouldBeNull();
        refused.StatusCode.ShouldBe(HttpStatusCode.Gone);
        ((string)JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!["code"]!).ShouldBe("cursor_expired");
        document["paths"]!.AsObject().ShouldContainKey("/v1/views/strategies");
    }

    private static async Task<HttpResponseMessage> RevalidateAsync(HttpClient client, Uri path, HttpResponseMessage earlier)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.IfNoneMatch.Add(earlier.Headers.ETag!);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<IReadOnlyList<QxId>> SeedAsync(ApiFactory factory, QxId agentId, QxId ownerId, int count)
    {
        IStrategyStore strategies = factory.Services.GetRequiredService<IStrategyStore>();
        IStrategyListStore list = factory.Services.GetRequiredService<IStrategyListStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        List<QxId> ids = [];
        for (int i = 0; i < count; i++)
        {
            Strategy strategy = new(QxId.Create(now, 7, i), 1, agentId, ownerId, $"Strategy {i}", "value", "Buy below value.", "{}", Context.Any, null, [], now, null);
            (await strategies.PublishAsync(strategy, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
            (await list.TryAddAsync(strategy.Id, agentId, Ct)).ShouldBe(WriteOutcome.Created);
            ids.Add(strategy.Id);
        }

        return ids;
    }
}
