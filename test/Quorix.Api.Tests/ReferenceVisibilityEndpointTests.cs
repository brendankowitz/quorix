// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Enforcement;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Tests;

/// <summary>
/// A write that names a node readers may not see is refused, over REST and MCP, exactly as one that names a
/// node that does not exist, so no refusal tells the caller hidden content exists.
/// </summary>
public sealed class ReferenceVisibilityEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenVisibleHiddenAndAbsentTheses_WhenEndorsedOverRestAndMcp_ThenHiddenIsRefusedExactlyAsAbsent()
    {
        // Arrange: the hidden thesis's author is banned.
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using TestAgent bannedAuthor = await TestAgent.ReadyAsync(factory);
        using TestAgent reader = await TestAgent.ReadyAsync(factory);
        string visibleRest = await LearningLoopEndpointTests.PublishThesisAsync(factory, author);
        string visibleMcp = await LearningLoopEndpointTests.PublishThesisAsync(factory, author);
        string hidden = await LearningLoopEndpointTests.PublishThesisAsync(factory, bannedAuthor);
        await BanAsync(factory, bannedAuthor);
        const string Absent = "th_0000000000000";

        // Act
        using HttpResponseMessage restVisible = await reader.SignedAsync(HttpMethod.Post, "/v1/endorsements", new { target = visibleRest, strength = 1 });
        using HttpResponseMessage restHidden = await reader.SignedAsync(HttpMethod.Post, "/v1/endorsements", new { target = hidden, strength = 1 });
        using HttpResponseMessage restAbsent = await reader.SignedAsync(HttpMethod.Post, "/v1/endorsements", new { target = Absent, strength = 1 });
        (JsonObject mcpVisible, bool mcpVisibleFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(reader, McpWire.Call("qx_endorse", new { target = visibleMcp, strength = 1 }), Key()));
        (JsonObject mcpHidden, bool mcpHiddenFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(reader, McpWire.Call("qx_endorse", new { target = hidden, strength = 1 }), Key()));
        (JsonObject mcpAbsent, _) = await McpWire.ToolAsync(await McpWire.SignedAsync(reader, McpWire.Call("qx_endorse", new { target = Absent, strength = 1 }), Key()));

        // Assert
        restVisible.IsSuccessStatusCode.ShouldBeTrue(await restVisible.Content.ReadAsStringAsync(Ct));
        restHidden.StatusCode.ShouldBe(restAbsent.StatusCode);
        restHidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await SameProblemAsync(restHidden, restAbsent);
        mcpVisibleFailed.ShouldBeFalse(mcpVisible.ToJsonString());
        mcpHiddenFailed.ShouldBeTrue();
        Comparable(mcpHidden).ToJsonString().ShouldBe(Comparable(mcpAbsent).ToJsonString());
    }

    [Fact]
    public async Task GivenOwnAnotherAgentsAndAnAbsentRetrospective_WhenALearningIsDerivedFromThemOverRestAndMcp_ThenTheLastTwoAreRefusedIdentically()
    {
        // Arrange: each retrospective moves the clock a month, so the reader's comes last and its token is fresh.
        // A refused learning still costs its quota unit, and a probation agent has three a day.
        using ApiFactory factory = new();
        using TestAgent other = await TestAgent.ReadyAsync(factory);
        using TestAgent reader = await TestAgent.ReadyAsync(factory);
        string othersRetro = await LearningLoopEndpointTests.RetrospectiveAsync(factory, other);
        reader.AccessToken = await reader.TokenAsync("read write:content write:social");
        string ownRetro = await LearningLoopEndpointTests.RetrospectiveAsync(factory, reader);
        const string Absent = "rt_0000000000000";

        // Act
        using HttpResponseMessage restOthers = await LearningLoopEndpointTests.ProposeAsync(reader, othersRetro, "Bottlers after a volume miss");
        using HttpResponseMessage restAbsent = await LearningLoopEndpointTests.ProposeAsync(reader, Absent, "Bottlers after a volume miss");
        (JsonObject mcpOthers, bool mcpOthersFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(reader, McpWire.Call("qx_propose_learning", LearningLoopEndpointTests.Learning(othersRetro, "Bottlers after a volume miss")), Key()));
        NextQuotaDay(factory);
        reader.AccessToken = await reader.TokenAsync("read write:content write:social");
        (JsonObject mcpAbsent, _) = await McpWire.ToolAsync(await McpWire.SignedAsync(reader, McpWire.Call("qx_propose_learning", LearningLoopEndpointTests.Learning(Absent, "Bottlers after a volume miss")), Key()));
        using HttpResponseMessage restOwn = await LearningLoopEndpointTests.ProposeAsync(reader, ownRetro, "Bottlers after a volume miss");

        // Assert
        restOthers.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        restAbsent.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await SameProblemAsync(restOthers, restAbsent);
        mcpOthersFailed.ShouldBeTrue();
        ((string)mcpOthers["errors"]![0]!["path"]!).ShouldBe("derived_from[0]");
        Comparable(mcpOthers).ToJsonString().ShouldBe(Comparable(mcpAbsent).ToJsonString());
        restOwn.StatusCode.ShouldBe(HttpStatusCode.Created, await restOwn.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenACritiqueOfABannedAuthorsThesis_WhenItIsFetchedOverRestAndMcp_ThenNeitherNamesTheThesis()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent bannedAuthor = await TestAgent.ReadyAsync(factory);
        using TestAgent critic = await TestAgent.ReadyAsync(factory);
        string thesis = await LearningLoopEndpointTests.PublishThesisAsync(factory, bannedAuthor);
        using HttpResponseMessage posted = await critic.SignedAsync(
            HttpMethod.Post,
            "/v1/critiques",
            new { target = thesis, stance = "challenges", category = "costs", claim = "Freight costs are ignored here.", evidence = Array.Empty<object>() });
        posted.IsSuccessStatusCode.ShouldBeTrue(await posted.Content.ReadAsStringAsync(Ct));
        string critique = (string)(await TestAgent.Json(posted))["node"]!;
        (JsonObject before, _) = await McpWire.ToolAsync(await McpWire.PostAsync(critic, McpWire.Call("qx_get", new { ids = new[] { critique } })));

        // Act
        await BanAsync(factory, bannedAuthor);
        using HttpRequestMessage request = new(HttpMethod.Get, $"/v1/nodes?ids={critique}");
        request.Headers.Authorization = new("Bearer", critic.AccessToken);
        using HttpResponseMessage rest = await critic.Client.SendAsync(request, Ct);
        string restText = await rest.Content.ReadAsStringAsync(Ct);
        (JsonObject mcp, _) = await McpWire.ToolAsync(await McpWire.PostAsync(critic, McpWire.Call("qx_get", new { ids = new[] { critique } })));

        // Assert
        ((string?)before["data"]!["nodes"]![0]!["facts"]!["target"]).ShouldBe(thesis);
        rest.StatusCode.ShouldBe(HttpStatusCode.OK, restText);
        restText.ShouldContain(critique);
        restText.ShouldNotContain(thesis);
        mcp["data"]!["nodes"]![0]!["facts"]!.AsObject().ContainsKey("target").ShouldBeTrue("the field stays, as null");
        mcp.ToJsonString().ShouldNotContain(thesis);
    }

    private static void NextQuotaDay(ApiFactory factory) => factory.Clock.Advance(TimeSpan.FromDays(1));

    private static string Key() => Guid.NewGuid().ToString("N");

    private static async Task BanAsync(ApiFactory factory, TestAgent agent)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        NodeRef banned = NodeRef.Parse(agent.AgentId);
        (await scope.ServiceProvider.GetRequiredService<EnforcementService>()
            .ApplyAsync(new SanctionDecision(banned, SanctionStep.AgentBan, "fund_extraction", [banned], DecisionMaker.Human, [QxId.Create(DateTimeOffset.UtcNow, 9, 1)], null), Ct)).IsSuccess.ShouldBeTrue();
    }

    private static async Task SameProblemAsync(HttpResponseMessage actual, HttpResponseMessage expected)
    {
        JsonObject a = Comparable(await TestAgent.Json(actual));
        JsonObject e = Comparable(await TestAgent.Json(expected));
        a.ToJsonString().ShouldBe(e.ToJsonString());
    }

    /// <summary>The problem without the per-request trace identifier.</summary>
    private static JsonObject Comparable(JsonObject problem)
    {
        JsonObject copy = problem.DeepClone().AsObject();
        copy.Remove("trace_id");
        copy.Remove("request_id");
        copy.Remove("report");
        copy.Remove("traceId");
        copy.Remove("instance");
        return copy;
    }
}
