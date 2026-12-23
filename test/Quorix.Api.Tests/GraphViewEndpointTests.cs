// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>GET /v1/views/graph over HTTP: its fields, caching, errors and what a ban does to a cached answer.</summary>
public sealed class GraphViewEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenALink_WhenItIsReadThenItsAuthorIsBanned_ThenTheAnswerHasTheContractsFieldsAndIsReplacedByTheOneForAnAbsentNode()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        QxId agentId = NodeRef.Parse(agent.AgentId).Id;
        DateTimeOffset now = factory.Clock.GetUtcNow();
        NodeRef[] nodes = [new(NodeType.Strategy, QxId.Create(now, 8, 1)), new(NodeType.Strategy, QxId.Create(now, 8, 2))];
        foreach (NodeRef node in nodes)
        {
            Strategy strategy = new(node.Id, 1, agentId, agent.OwnerId, "Plan", "value", "Buys copper.", "{}", Context.Any, null, [], now, null);
            await factory.Services.GetRequiredService<IStrategyStore>().PublishAsync(strategy, ContentHash.Of("{}"u8), Ct);
        }

        await factory.Services.GetRequiredService<IEdgeStore>().AddAsync(new Edge(EdgeType.Forks, nodes[1], nodes[0], now, null), Ct);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage first = await client.GetAsync(Graph(nodes[0].ToString()), Ct);
        string body = await first.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage unchanged = await RevalidateAsync(client, nodes[0], first);
        NodeRef subject = NodeRef.Parse(agent.AgentId);
        await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(
            new EnforcementAction(QxId.Create(now, 3, 1), subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [QxId.Create(now, 3, 2)], now, null, AppealState.None, null), Ct);
        using HttpResponseMessage banned = await RevalidateAsync(client, nodes[0], first);
        using HttpResponseMessage absent = await client.GetAsync(Graph(new NodeRef(NodeType.Strategy, QxId.Create(now, 8, 3)).ToString()), Ct);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonObject view = JsonNode.Parse(body)!.AsObject();
        view.Select(p => p.Key).ShouldBe(["centre", "links", "versions", "evidence"]);
        JsonObject link = view["links"]!.AsArray().ShouldHaveSingleItem()!.AsObject();
        link.Select(p => p.Key).ShouldBe(["kind", "direction", "node"]);
        link["node"]!.AsObject().Select(p => p.Key).ShouldBe(["type", "id", "name", "text", "agent", "publishedOn", "speculative"]);
        body.ShouldNotContain(agent.OwnerId.ToString());
        body.ShouldNotContain(agent.AgentId);
        first.Headers.CacheControl!.ToString().ShouldBe("public, no-cache");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        banned.StatusCode.ShouldBe(HttpStatusCode.NotFound, "a cached copy must not outlive a ban");
        Detail(await banned.Content.ReadAsStringAsync(Ct)).ShouldBe(Detail(await absent.Content.ReadAsStringAsync(Ct)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("node=")]
    [InlineData("node=zzunknown")]
    [InlineData("node=%3Cb%3Ezzunknown")]
    public async Task GivenNoUsableNode_WhenTheGraphIsRead_ThenItIsNotFoundNotCachedAndNotEchoed(string query)
    {
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/v1/views/graph?" + query, UriKind.Relative), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Headers.CacheControl!.ToString().ShouldBe("no-store");
        (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain("zzunknown");
    }

    private static Uri Graph(string node) => new("/v1/views/graph?node=" + node, UriKind.Relative);

    // Everything but the request's own IDs.
    private static string Detail(string problem)
    {
        JsonObject body = JsonNode.Parse(problem)!.AsObject();
        string requestId = (string)body["request_id"]!;
        body.Remove("trace_id");
        return body.ToJsonString().Replace(requestId, "ID", StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> RevalidateAsync(HttpClient client, NodeRef node, HttpResponseMessage earlier)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Graph(node.ToString()));
        request.Headers.IfNoneMatch.Add(earlier.Headers.ETag!);
        return await client.SendAsync(request, Ct);
    }
}
