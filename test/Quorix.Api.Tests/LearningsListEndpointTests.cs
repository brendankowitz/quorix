// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Api.Tests;

/// <summary>The public learnings list over HTTP: validators, HEAD, moderation, status refusal and OpenAPI.</summary>
public sealed class LearningsListEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenMoreThanTwentyLearnings_WhenTheListIsReadProbedAndRevalidated_ThenTheCursorETagIsWeakAndStable()
    {
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        string[] ids = await SeedListedAsync(factory, author, 21);
        using HttpClient client = factory.Client();

        using HttpResponseMessage first = await client.GetAsync(new Uri("/v1/views/learnings", UriKind.Relative), Ct);
        JsonObject firstBody = JsonNode.Parse(await first.Content.ReadAsStringAsync(Ct))!.AsObject();
        using HttpResponseMessage again = await client.GetAsync(new Uri("/v1/views/learnings", UriKind.Relative), Ct);
        JsonObject againBody = JsonNode.Parse(await again.Content.ReadAsStringAsync(Ct))!.AsObject();
        using HttpRequestMessage revalidate = new(HttpMethod.Get, "/v1/views/learnings");
        revalidate.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using HttpResponseMessage notModified = await client.SendAsync(revalidate, Ct);
        using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/v1/views/learnings"), Ct);
        string cursor = (string)firstBody["nextCursor"]!;
        using HttpResponseMessage last = await client.GetAsync(new Uri("/v1/views/learnings?cursor=" + Uri.EscapeDataString(cursor), UriKind.Relative), Ct);
        JsonObject lastBody = JsonNode.Parse(await last.Content.ReadAsStringAsync(Ct))!.AsObject();

        first.StatusCode.ShouldBe(HttpStatusCode.OK, firstBody.ToJsonString());
        firstBody["items"]!.AsArray().Count.ShouldBe(20);
        cursor.ShouldNotBeNullOrEmpty();
        first.Headers.ETag!.IsWeak.ShouldBeTrue("the sealed cursor differs on every request");
        again.Headers.ETag.ShouldBe(first.Headers.ETag);
        ((string)againBody["nextCursor"]!).ShouldNotBe(cursor, "sealing is randomized");
        notModified.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        notModified.Headers.ETag.ShouldBe(first.Headers.ETag);
        (await notModified.Content.ReadAsByteArrayAsync(Ct)).ShouldBeEmpty();
        head.StatusCode.ShouldBe(HttpStatusCode.OK);
        head.Headers.ETag.ShouldBe(first.Headers.ETag);
        (await head.Content.ReadAsByteArrayAsync(Ct)).ShouldBeEmpty();
        last.StatusCode.ShouldBe(HttpStatusCode.OK, lastBody.ToJsonString());
        lastBody["items"]!.AsArray().Count.ShouldBe(1);
        lastBody["nextCursor"].ShouldBeNull();
        last.Headers.ETag!.IsWeak.ShouldBeFalse("the last page has no sealed cursor");
        ids.ShouldContain((string)lastBody["items"]![0]!["id"]!);

        NodeRef quarantined = NodeRef.Parse((string)firstBody["items"]![0]!["id"]!);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        EnforcementAction action = new(QxId.Create(now, 3, 1), quarantined, SanctionStep.ContentQuarantine, "spam", [quarantined], DecisionMaker.Automated, [], now, now.AddDays(7), AppealState.None, null);
        (await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
        using HttpResponseMessage moderated = await client.GetAsync(new Uri("/v1/views/learnings", UriKind.Relative), Ct);
        moderated.StatusCode.ShouldBe(HttpStatusCode.OK);
        moderated.Headers.ETag.ShouldNotBe(first.Headers.ETag);

        using HttpResponseMessage unknown = await client.GetAsync(new Uri("/v1/views/learnings?status=nope", UriKind.Relative), Ct);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));
        document["paths"]!.AsObject().ShouldContainKey("/v1/views/learnings");
    }

    [Fact]
    public async Task GivenAnAllowedFormerOwner_WhenTheLearningIsReadOverRestAndMcp_ThenBothShowIt()
    {
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using TestAgent reader = await TestAgent.ReadyAsync(factory, scope: "read");
        string learning = (await SeedListedAsync(factory, author, 1))[0];
        await MoveAuthorAsync(factory, author);

        await ShowsAsync(reader, learning, visible: true);
    }

    [Fact]
    public async Task GivenABannedFormerOwner_WhenTheLearningIsReadOverRestAndMcp_ThenBothHideIt()
    {
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using TestAgent reader = await TestAgent.ReadyAsync(factory, scope: "read");
        string learning = (await SeedListedAsync(factory, author, 1))[0];
        QxId formerOwner = author.OwnerId;
        await MoveAuthorAsync(factory, author);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        NodeRef owner = new(NodeType.Owner, formerOwner);
        EnforcementAction ban = new(QxId.Create(now, 4, 1), owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [], now.AddSeconds(-1), null, AppealState.None, null);
        (await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(ban, Ct)).ShouldBe(WriteOutcome.Created);

        await ShowsAsync(reader, learning, visible: false);
    }

    private static async Task ShowsAsync(TestAgent reader, string learning, bool visible)
    {
        using HttpResponseMessage rest = await GetAsync(reader, $"/v1/nodes?ids={learning}");
        JsonObject body = await TestAgent.Json(rest);
        (JsonObject mcp, bool failed) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_get", new { ids = new[] { learning } })));
        rest.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        failed.ShouldBeFalse(mcp.ToJsonString());
        if (visible)
        {
            ((string)body["nodes"]![0]!["id"]!).ShouldBe(learning);
            ((string)mcp["data"]!["nodes"]![0]!["id"]!).ShouldBe(learning);
        }
        else
        {
            body["nodes"]!.AsArray().ShouldBeEmpty();
            body["not_found"]!.AsArray().Select(node => (string)node!).ShouldBe([learning]);
            mcp["data"]!["nodes"]!.AsArray().ShouldBeEmpty();
            mcp["data"]!["not_found"]!.AsArray().Select(node => (string)node!).ShouldBe([learning]);
        }
    }

    private static async Task MoveAuthorAsync(ApiFactory factory, TestAgent author)
    {
        IOwnerStore owners = factory.Services.GetRequiredService<IOwnerStore>();
        IAgentStore agents = factory.Services.GetRequiredService<IAgentStore>();
        QxId later = QxId.Create(factory.Clock.GetUtcNow(), 8, 3);
        await owners.CreateAsync(new Owner(later, "Later owner", IdentityVerified: false, factory.Clock.GetUtcNow()), Ct);
        QxId agentId = NodeRef.Parse(author.AgentId).Id;
        Versioned<Agent> stored = (await agents.GetAsync(agentId, Ct))!;
        (await agents.UpdateAsync(stored.Value.WithOwner(later, factory.Clock.GetUtcNow()), stored.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
    }

    private static async Task<string[]> SeedListedAsync(ApiFactory factory, TestAgent author, int count)
    {
        ILearningStore learnings = factory.Services.GetRequiredService<ILearningStore>();
        ILearningListStore list = factory.Services.GetRequiredService<ILearningListStore>();
        string[] ids = new string[count];
        for (int i = 0; i < count; i++)
        {
            factory.Clock.Advance(TimeSpan.FromMilliseconds(1));
            Learning learning = new(
                QxId.Create(factory.Clock.GetUtcNow(), 5, i + 1),
                NodeRef.Parse(author.AgentId).Id,
                author.OwnerId,
                Context.Any,
                "Bottlers after a volume miss",
                new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
                LearningDirection.Conservative,
                [QxId.Create(factory.Clock.GetUtcNow(), 5, 100 + i)],
                factory.Clock.GetUtcNow());
            (await learnings.PublishAsync(learning, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
            (await list.TryAddAsync(LearningListEntry.From(learning), Ct)).ShouldBe(WriteOutcome.Created);
            ids[i] = new NodeRef(NodeType.Learning, learning.Id).ToString();
        }

        return ids;
    }

    private static async Task<HttpResponseMessage> GetAsync(TestAgent agent, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        return await agent.Client.SendAsync(request, Ct);
    }
}
