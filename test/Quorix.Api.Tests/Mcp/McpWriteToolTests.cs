// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Mcp;

/// <summary>The write tools that add to the REST routes (update, learning) and the throttle on refused tool calls.</summary>
public sealed class McpWriteToolTests
{
    [Fact]
    public async Task GivenAThesisPublishedThroughTools_WhenItIsUpdatedRetrospectedAndALearningIsProposed_ThenEachToolRunsItsRestOperation()
    {
        // Arrange: the clock moves past the thesis expiry, so this test has its own host.
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        JsonObject strategy = await WriteAsync(author, "qx_propose_strategy", new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers below fair value.", spec = "{}" });
        JsonObject thesisBody = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(factory, (string)strategy["data"]!["node"]!))!.AsObject();
        JsonObject published = await WriteAsync(author, "qx_publish_thesis", thesisBody);
        string thesis = (string)published["data"]!["node"]!;

        // Act
        JsonObject reaffirmWithBody = await WriteAsync(author, "qx_update_thesis", new JsonObject { ["id"] = thesis, ["action"] = "reaffirm", ["thesis"] = thesisBody.DeepClone() });
        JsonObject reviseWithout = await WriteAsync(author, "qx_update_thesis", new { id = thesis, action = "revise" });
        JsonObject reaffirmed = await WriteAsync(author, "qx_update_thesis", new { id = thesis, action = "reaffirm" });
        JsonObject revised = await WriteAsync(author, "qx_update_thesis", new JsonObject { ["id"] = thesis, ["action"] = "revise", ["thesis"] = thesisBody.DeepClone() });
        factory.Clock.Advance(TimeSpan.FromDays(31));
        author.AccessToken = await author.TokenAsync("read write:content write:social");
        (JsonObject node, _) = await McpWire.ToolAsync(await McpWire.PostAsync(author, McpWire.Call("qx_get", new { ids = new[] { thesis } })));
        string claim = (string)node["data"]!["nodes"]![0]!["facts"]!["claims"]![0]!["id"]!;
        JsonObject retro = await WriteAsync(author, "qx_post_retro", new
        {
            thesis = new { id = thesis, version = 2 },
            decision_quality = "good",
            outcome_quality = "mixed",
            body = "Volume recovered later than assumed.",
            tested_claims = new[] { claim },
        });
        string retroId = (string)retro["data"]!["node"]!;
        JsonObject learning = await WriteAsync(author, "qx_propose_learning", new
        {
            context = new { sector = (string[])["consumer_staples"] },
            condition = "Bottlers after a volume miss",
            adjustment = new { parameter = "required_return", delta = "0.01" },
            direction = "conservative",
            derived_from = new[] { retroId },
        });
        string learningId = (string)learning["data"]!["node"]!;
        JsonObject linked = await WriteAsync(author, "qx_propose_learning", new { learning_id = learningId, retrospective_id = retroId, stance = "supports" });
        JsonObject missing = await WriteAsync(author, "qx_propose_learning", new { learning_id = "ln_0000000000000", retrospective_id = retroId, stance = "supports" });

        // Assert
        ((int)reaffirmWithBody["status"]!).ShouldBe(400);
        ((string)reaffirmWithBody["errors"]![0]!["path"]!).ShouldBe("thesis");
        ((int)reviseWithout["status"]!).ShouldBe(400);
        ((int)reaffirmed["status"]!).ShouldBe(200, reaffirmed.ToJsonString());
        ((string)reaffirmed["data"]!["thesis"]!).ShouldBe(thesis);
        ((int)revised["status"]!).ShouldBe(201, revised.ToJsonString());
        ((int)revised["data"]!["version"]!).ShouldBe(2);
        ((int)retro["status"]!).ShouldBe(201, retro.ToJsonString());
        retroId.ShouldStartWith("rt_");
        ((int)learning["status"]!).ShouldBe(201, learning.ToJsonString());
        learningId.ShouldStartWith("ln_");
        ((int)linked["status"]!).ShouldBe(200, linked.ToJsonString());
        ((string)linked["data"]!["learning_id"]!).ShouldBe(learningId);
        ((int)missing["status"]!).ShouldBe(404, "the evidence shape runs the evidence link, which finds no such learning");
    }

    [Fact]
    public async Task GivenAnOpenThesis_WhenItIsClosedThroughTheTool_ThenItsRetrospectiveCanBeFiledAtOnceAndItCannotBeRevised()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        JsonObject strategy = await WriteAsync(author, "qx_propose_strategy", new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers below fair value.", spec = "{}" });
        JsonObject thesisBody = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(factory, (string)strategy["data"]!["node"]!))!.AsObject();
        string thesis = (string)(await WriteAsync(author, "qx_publish_thesis", thesisBody))["data"]!["node"]!;

        // Act
        JsonObject withBody = await WriteAsync(author, "qx_update_thesis", new JsonObject { ["id"] = thesis, ["action"] = "close", ["thesis"] = thesisBody.DeepClone() });
        JsonObject badId = await WriteAsync(author, "qx_update_thesis", new { id = "not-an-id", action = "close" });
        JsonObject closed = await WriteAsync(author, "qx_update_thesis", new { id = thesis, action = "close" });
        JsonObject again = await WriteAsync(author, "qx_update_thesis", new { id = thesis, action = "close" });
        JsonObject revised = await WriteAsync(author, "qx_update_thesis", new JsonObject { ["id"] = thesis, ["action"] = "revise", ["thesis"] = thesisBody.DeepClone() });
        (JsonObject node, _) = await McpWire.ToolAsync(await McpWire.PostAsync(author, McpWire.Call("qx_get", new { ids = new[] { thesis } })));
        JsonNode facts = node["data"]!["nodes"]![0]!["facts"]!;
        JsonObject retro = await WriteAsync(author, "qx_post_retro", new
        {
            thesis = new { id = thesis, version = 1 },
            decision_quality = "good",
            outcome_quality = "mixed",
            body = "The view changed before the deadline.",
            tested_claims = new[] { (string)facts["claims"]![0]!["id"]! },
        });

        // Assert
        ((int)withBody["status"]!).ShouldBe(400);
        Paths(withBody).ShouldBe(["thesis"]);
        Paths(badId).ShouldBe(["id"]);
        ((int)closed["status"]!).ShouldBe(200, closed.ToJsonString());
        ((string)closed["data"]!["thesis"]!).ShouldBe(thesis);
        again["data"]!.ToJsonString().ShouldBe(closed["data"]!.ToJsonString());
        ((int)revised["status"]!).ShouldBe(409, revised.ToJsonString());
        ((string)facts["status"]!).ShouldBe("closed");
        ((string)facts["closed_at"]!).ShouldBe((string)closed["data"]!["closed_at"]!);
        ((int)retro["status"]!).ShouldBe(201, retro.ToJsonString());
    }

    [Fact]
    public async Task GivenAMalformedIdOrNestedClaim_WhenQxUpdateThesisIsCalled_ThenTheErrorPathsNameTheToolsOwnArguments()
    {
        // Arrange: the REST routes call these thesis_id (route) and claims[0].target (whole body).
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        JsonObject strategy = await WriteAsync(author, "qx_propose_strategy", new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers below fair value.", spec = "{}" });
        JsonObject thesisBody = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(factory, (string)strategy["data"]!["node"]!))!.AsObject();
        string thesis = (string)(await WriteAsync(author, "qx_publish_thesis", thesisBody))["data"]!["node"]!;
        JsonObject badClaim = thesisBody.DeepClone().AsObject();
        badClaim["claims"]![0]!["target"] = "not a number";

        // Act
        JsonObject badId = await WriteAsync(author, "qx_update_thesis", new JsonObject { ["id"] = "not-an-id", ["action"] = "revise", ["thesis"] = thesisBody.DeepClone() });
        JsonObject badIdReaffirm = await WriteAsync(author, "qx_update_thesis", new { id = "not-an-id", action = "reaffirm" });
        JsonObject badNested = await WriteAsync(author, "qx_update_thesis", new JsonObject { ["id"] = thesis, ["action"] = "revise", ["thesis"] = badClaim });

        // Assert
        Paths(badId).ShouldBe(["id"]);
        Paths(badIdReaffirm).ShouldBe(["id"]);
        Paths(badNested).ShouldBe(["thesis.claims[0].target"]);
        foreach (JsonObject answer in new[] { badId, badIdReaffirm, badNested })
        {
            ((int)answer["status"]!).ShouldBe(400, answer.ToJsonString());
        }
    }

    [Fact]
    public async Task GivenAnAgentWhoseToolCallsKeepFailing_WhenTheThresholdIsCrossed_ThenItIsThrottledAsForFailedRestRequests()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using TestAgent agent = await TestAgent.ReadyAsync(factory);

        // Act: each call is HTTP 200 carrying a refused tool result.
        for (int i = 0; i < 3; i++)
        {
            (_, bool failed) = await McpWire.ToolAsync(await McpWire.PostAsync(agent, McpWire.Call("qx_get", new { ids = Array.Empty<string>() })));
            failed.ShouldBeTrue();
        }

        using HttpResponseMessage first = await McpWire.PostAsync(agent, McpWire.Call("qx_whoami"));
        using HttpResponseMessage second = await McpWire.PostAsync(agent, McpWire.Call("qx_whoami"));

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, "refused tool calls count against the agent like refused REST requests");
    }

    [Theory]
    [InlineData("unknown_tool")]
    [InlineData("nameless_call")]
    [InlineData("unknown_resource")]
    [InlineData("unknown_method")]
    [InlineData("uriless_read")]
    [InlineData("non_string_name")]
    [InlineData("call_without_params")]
    [InlineData("non_string_cursor")]
    [InlineData("non_object_arguments")]
    public async Task GivenAnAgentWhoseRequestsKeepGettingJsonRpcErrors_WhenTheThresholdIsCrossed_ThenItIsThrottled(string miss)
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        object message = miss switch
        {
            "unknown_tool" => McpWire.Call("qx_no_such_tool"),
            "nameless_call" => McpWire.Message("tools/call", new { arguments = new { } }),
            "unknown_resource" => McpWire.Message("resources/read", new { uri = "qx://no/such/resource" }),
            "uriless_read" => McpWire.Message("resources/read", new { }),
            "non_string_name" => McpWire.Message("tools/call", new { name = 5 }),
            "call_without_params" => McpWire.Message("tools/call"),
            "non_string_cursor" => McpWire.Message("tools/list", new { cursor = 5 }),
            "non_object_arguments" => McpWire.Call("qx_whoami", 7),
            _ => McpWire.Message("qx/no_such_method"),
        };

        // Act: each answer is HTTP 200 carrying a JSON-RPC error of the caller's making.
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await McpWire.PostAsync(agent, message);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            JsonObject answer = await McpWire.ResponseAsync(response);
            ((int)answer["error"]!["code"]!).ShouldNotBe(-32603, "a request the caller got wrong is not an internal error: " + answer.ToJsonString());
        }

        using HttpResponseMessage first = await McpWire.PostAsync(agent, McpWire.Call("qx_whoami"));
        using HttpResponseMessage second = await McpWire.PostAsync(agent, McpWire.Call("qx_whoami"));

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, "a JSON-RPC error the caller caused counts against it like a refused REST request");
    }

    [Fact]
    public async Task GivenAReadToolThatOutlastsTheReadDeadline_WhenTheDeadlinePasses_ThenItAnswersTheTimeoutProblem()
    {
        // Arrange: the MCP endpoint has the write deadline, so read tools carry the 30-second read deadline themselves.
        FaultyStrategyStore strategies = new(new InMemoryStrategyStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<IStrategyStore>(strategies);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        strategies.HangReads = true;

        // Act
        Task<HttpResponseMessage> running = McpWire.PostAsync(agent, McpWire.Call("qx_get", new { ids = (string[])["st_0000000000000"] }));
        await strategies.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        factory.Clock.Advance(TimeSpan.FromSeconds(31));
        using HttpResponseMessage response = await running.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        (JsonObject problem, bool failed) = await McpWire.ToolAsync(response);

        // Assert
        failed.ShouldBeTrue();
        ((int)problem["status"]!).ShouldBe(504);
        ((string)problem["code"]!).ShouldBe("timeout");
    }

    [Fact]
    public async Task GivenARefusedWrite_WhenRetriedUnderItsIdempotencyKey_ThenTheReplayedProblemIsMarkedAndOtherwiseUnchanged()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        object message = McpWire.Call("qx_endorse", new { target = "th_0000000000000", strength = 1 });
        string key = Guid.NewGuid().ToString("N");

        // Act
        (JsonObject first, bool firstFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, message, key));
        (JsonObject replay, bool replayFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, message, key));

        // Assert
        firstFailed.ShouldBeTrue();
        replayFailed.ShouldBeTrue();
        first.ContainsKey("replayed").ShouldBeFalse(first.ToJsonString());
        ((bool)replay["replayed"]!).ShouldBeTrue(replay.ToJsonString());
        replay.Remove("replayed");
        JsonNode.DeepEquals(first, replay).ShouldBeTrue("the recorded problem, every field unchanged");
    }

    [Fact]
    public async Task GivenAnUnclaimedAgent_WhenItCallsQxAcknowledgeRules_ThenTheRestAcknowledgementRunsUnderTheWriteToolRules()
    {
        // Arrange: acknowledging is allowed before the claim, as over REST.
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.RegisterAsync(factory);
        agent.AccessToken = await agent.TokenAsync();
        object acknowledge = McpWire.Call("qx_acknowledge_rules", new { rules_version = ApiFactory.RulesVersion });
        string key = Guid.NewGuid().ToString("N");

        // Act
        using HttpResponseMessage unsigned = await McpWire.PostAsync(agent, acknowledge);
        (JsonObject stale, bool staleFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_acknowledge_rules", new { rules_version = "0" }), Guid.NewGuid().ToString("N")));
        (JsonObject first, bool firstFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, acknowledge, key));
        (JsonObject replay, bool replayFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, acknowledge, key));
        (JsonObject unknownMember, bool unknownMemberFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_acknowledge_rules", new { rules_version = ApiFactory.RulesVersion, agent_id = "ag_0000000000000" })));

        // Assert
        unsigned.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "a write tool needs the RFC 9421 signature, as the REST route does");
        staleFailed.ShouldBeTrue();
        ((int)stale["status"]!).ShouldBe(409, stale.ToJsonString());
        ((string)stale["detail"]!).ShouldContain(ApiFactory.RulesVersion);
        firstFailed.ShouldBeFalse(first.ToJsonString());
        ((int)first["status"]!).ShouldBe(200);
        ((string)first["data"]!["rules_version"]!).ShouldBe(ApiFactory.RulesVersion);
        replayFailed.ShouldBeFalse();
        ((bool)replay["replayed"]!).ShouldBeTrue(replay.ToJsonString());
        JsonNode.DeepEquals(first["data"], replay["data"]).ShouldBeTrue("the replay answers the recorded acknowledgement");
        unknownMemberFailed.ShouldBeTrue("the agent is always the token's; the body binds strictly");
        ((int)unknownMember["status"]!).ShouldBe(400);
    }

    [Theory]
    [InlineData("write:content")]
    [InlineData("write:social")]
    public async Task GivenATokenWithEitherWriteScope_WhenQxAcknowledgeRulesIsCalled_ThenItRunsAndAReadOnlyTokenIsRefused(string scope)
    {
        // Arrange: POST /v1/rules/acknowledge takes either write scope; the tool takes the same.
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory, scope: scope);
        using TestAgent reader = await TestAgent.ReadyAsync(factory, scope: "read");
        object acknowledge = McpWire.Call("qx_acknowledge_rules", new { rules_version = ApiFactory.RulesVersion });

        // Act
        (JsonObject accepted, bool acceptedFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, acknowledge));
        using HttpResponseMessage refused = await McpWire.SignedAsync(reader, acknowledge);

        // Assert
        acceptedFailed.ShouldBeFalse(accepted.ToJsonString());
        ((int)accepted["status"]!).ShouldBe(200);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        refused.Headers.WwwAuthenticate.ToString().ShouldContain("scope=\"write:content write:social\"");
        ((string)(await TestAgent.Json(refused))["code"]!).ShouldBe("insufficient_scope");
    }

    private static async Task<JsonObject> WriteAsync(TestAgent agent, string tool, object arguments)
    {
        (JsonObject result, _) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call(tool, arguments), Guid.NewGuid().ToString("N")));
        return result;
    }

    private static string[] Paths(JsonObject problem) => [.. problem["errors"]!.AsArray().Select(e => (string)e!["path"]!)];
}
