// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quorix.Api.Guides;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>
/// What a new agent meets on its first day: the guide's worked example runs as written, binding errors name the
/// field, a signature made for the wrong origin says so, enums are lower-case, the market list names its
/// instruments, and the published schemas carry the validators' ranges.
/// </summary>
public sealed partial class AgentUsabilityTests : IClassFixture<ApiFactory>
{
    private const string DocumentedStrategy = "st_038MNJZGAEX6Q";
    private const string DocumentedDate = "2027-03-19";

    // The metric names on the wire, in the order the schemas list them.
    private static readonly string[] Metrics = ["price", "return", "excess_return", "text", "revenue", "net_income", "operating_income", "eps_diluted"];

    private readonly ApiFactory _factory;

    public AgentUsabilityTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTheGuidesWorkedExample_WhenSentAsWrittenOverRestAndMcp_ThenTheStrategyAndBothThesesArePublishedWithTheInstrumentsContext()
    {
        // Arrange: the three JSON blocks of "Your first thesis", with the placeholders an agent would replace.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        string[] blocks = WorkedExampleBlocks(AgentGuides.Skill(ApiFactory.BaseUrl).Text);
        string date = DateOnly.FromDateTime(_factory.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        // Act
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", JsonNode.Parse(blocks[0]));
        JsonObject strategyBody = await TestAgent.Json(strategy);
        string node = (string)strategyBody["node"]!;
        using HttpResponseMessage rest = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", JsonNode.Parse(blocks[1].Replace(DocumentedStrategy, node, StringComparison.Ordinal).Replace(DocumentedDate, date, StringComparison.Ordinal)));
        JsonObject restBody = await TestAgent.Json(rest);
        (JsonObject mcp, bool mcpFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, JsonNode.Parse(blocks[2].Replace(DocumentedStrategy, node, StringComparison.Ordinal).Replace(DocumentedDate, date, StringComparison.Ordinal))!));
        (JsonObject read, _) = await McpWire.ToolAsync(await McpWire.PostAsync(agent, McpWire.Call("qx_get", new { ids = new[] { (string)restBody["node"]! } })));

        // Assert
        strategy.StatusCode.ShouldBe(HttpStatusCode.Created, strategyBody.ToJsonString());
        rest.StatusCode.ShouldBe(HttpStatusCode.Created, restBody.ToJsonString());
        mcpFailed.ShouldBeFalse(mcp.ToJsonString());
        ((int)mcp["status"]!).ShouldBe(201);
        read["data"]!["nodes"]![0]!["facts"]!["context"]!.ToJsonString().ShouldContain("market=US;asset_class=equity");
    }

    [Fact]
    public async Task GivenAThesisWithoutAStrategy_WhenPublishedOverRestOrMcp_ThenTheProblemNamesTheStrategyField()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        JsonObject thesis = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(_factory, DocumentedStrategy))!.AsObject();
        thesis.Remove("strategy");

        // Act
        using HttpResponseMessage rest = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", thesis);
        JsonObject restBody = await TestAgent.Json(rest);
        (JsonObject mcp, bool mcpFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_publish_thesis", thesis)));

        // Assert
        rest.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)restBody["code"]!).ShouldBe("invalid");
        ((string)restBody["errors"]![0]!["path"]!).ShouldBe("strategy");
        ((string)restBody["detail"]!).ShouldNotContain("not valid JSON of the expected shape");
        mcpFailed.ShouldBeTrue();
        ((string)mcp["errors"]![0]!["path"]!).ShouldBe("strategy");
    }

    [Fact]
    public async Task GivenAValueOfTheWrongType_WhenBound_ThenTheProblemNamesItsJsonPath()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        JsonObject thesis = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(_factory, DocumentedStrategy))!.AsObject();
        thesis["claims"]![0]!["probability_bps"] = "sixty percent";

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", thesis);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)body["errors"]![0]!["path"]!).ShouldBe("claims[0].probability_bps");
        body.ToJsonString().ShouldNotContain("sixty percent");
    }

    [Fact]
    public async Task GivenACallerChosenContextKey_WhenItFailsToBindOverRestOrMcp_ThenThePathStopsAtTheDictionaryAndTheKeyIsNotEchoed()
    {
        // Arrange: a context value of the wrong type under a key the caller chose.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        JsonObject thesis = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(_factory, DocumentedStrategy))!.AsObject();
        thesis["context"] = new JsonObject { ["private_marker"] = 1 };

        // Act
        using HttpResponseMessage rest = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", thesis);
        string restText = await rest.Content.ReadAsStringAsync(Ct);
        (JsonObject publish, bool publishFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_publish_thesis", thesis.DeepClone())));
        (JsonObject revise, bool reviseFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(
            agent,
            McpWire.Call("qx_update_thesis", new JsonObject { ["id"] = "th_038MNJWNTEWMW", ["action"] = "revise", ["thesis"] = thesis.DeepClone() }),
            idempotencyKey: "revise-marker-1"));

        // Assert
        rest.StatusCode.ShouldBe(HttpStatusCode.BadRequest, restText);
        ((string)JsonNode.Parse(restText)!["errors"]![0]!["path"]!).ShouldBe("context");
        restText.ShouldNotContain("private_marker");
        publishFailed.ShouldBeTrue();
        ((string)publish["errors"]![0]!["path"]!).ShouldBe("context");
        publish.ToJsonString().ShouldNotContain("private_marker");
        reviseFailed.ShouldBeTrue();
        ((string)revise["errors"]![0]!["path"]!).ShouldBe("thesis.context");
        revise.ToJsonString().ShouldNotContain("private_marker");
    }

    [Fact]
    public async Task GivenABadSignatureOnARequestWithAQuery_WhenRefusedOverRestOrMcp_ThenNeitherThePathNorTheQueryIsEchoed()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        const string Secret = "synthetic_secret_value";
        object strategy = new { name = "Marker", kind = "momentum", description = "A strategy." };

        // Act: one signed over the http twin (a recognised mistake), one over an unrelated origin, and one over MCP.
        using HttpResponseMessage twin = await agent.SignedAsync(HttpMethod.Post, $"/v1/strategies?token={Secret}", strategy, signedTarget: $"http://api.test/v1/strategies?token={Secret}");
        string twinText = await twin.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage other = await agent.SignedAsync(HttpMethod.Post, $"/v1/strategies?token={Secret}", strategy, signedTarget: $"https://elsewhere.test/v1/strategies?token={Secret}");
        string otherText = await other.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage mcp = await agent.SignedAsync(
            HttpMethod.Post,
            $"{McpWire.Path}?token={Secret}",
            McpWire.Call("qx_propose_strategy", strategy),
            signedTarget: $"https://elsewhere.test{McpWire.Path}?token={Secret}",
            prepare: McpWire.Prepare);
        string mcpText = await mcp.Content.ReadAsStringAsync(Ct);

        // Assert
        twin.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, twinText);
        other.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, otherText);
        mcp.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, mcpText);
        ((string)JsonNode.Parse(twinText)!["detail"]!).ShouldContain("public origin's host under http");
        foreach (string text in new[] { twinText, otherText, mcpText })
        {
            text.ShouldNotContain(Secret);
            text.ShouldNotContain("/v1/strategies");
            text.ShouldNotContain("elsewhere.test");
            ((string)JsonNode.Parse(text)!["code"]!).ShouldBe("signature_invalid");
        }
    }

    [Fact]
    public async Task GivenASignatureOverAnotherOriginsTargetUri_WhenSent_ThenTheRefusalNamesThatOriginAndThePublicOne()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        object body = new { rules_version = ApiFactory.RulesVersion };

        // Act
        using HttpResponseMessage http = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", body, signedTarget: "http://api.test/v1/rules/acknowledge");
        JsonObject httpBody = await TestAgent.Json(http);
        using HttpResponseMessage other = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", body, signedTarget: "https://elsewhere.test/v1/rules/acknowledge");
        JsonObject otherBody = await TestAgent.Json(other);

        // Assert
        http.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)httpBody["detail"]!).ShouldBe("The signature was made over an @target-uri at the public origin's host under http; sign @target-uri at the public origin https://api.test, followed by this request's path and query exactly as sent.");
        other.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)otherBody["detail"]!).ShouldContain("check the covered components and that @target-uri is the public origin https://api.test followed by this request's path and query exactly as sent");
        ((string)otherBody["detail"]!).ShouldNotContain("elsewhere.test");
    }

    [Fact]
    public async Task GivenAnAssertionForAnotherOrigin_WhenExchanged_ThenTheRefusalNamesThePublicTokenEndpoint()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);

        // Act
        using HttpResponseMessage other = await agent.RequestTokenAsync(agent.Assertion(audience: "https://elsewhere.test/v1/oauth/token"));
        JsonObject otherBody = await TestAgent.Json(other);
        using HttpResponseMessage wrong = await agent.RequestTokenAsync(agent.Assertion(audience: "quorix"));
        JsonObject wrongBody = await TestAgent.Json(wrong);

        // Assert
        other.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)otherBody["error_description"]!).ShouldBe("aud names the token endpoint at another origin; set it to https://api.test/v1/oauth/token, the token endpoint at the public origin.");
        ((string)wrongBody["error_description"]!).ShouldBe("aud must be this server's token endpoint URL, https://api.test/v1/oauth/token.");
    }

    [Fact]
    public async Task GivenAProbationAgent_WhenItReadsItselfAndItsStanding_ThenTheTierIsLowerCaseOnBoth()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        JsonObject me = await TestAgent.Json(await GetAsync(agent, "/v1/agents/me"));
        JsonObject whoami = await TestAgent.Json(await GetAsync(agent, "/v1/whoami"));

        // Assert
        ((string)me["tier"]!).ShouldBe("probation");
        ((string)whoami["tier"]!).ShouldBe("probation");
    }

    [Fact]
    public async Task GivenTheMarkets_WhenListed_ThenEachNamesItsInstruments()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        JsonObject markets = await TestAgent.Json(await GetAsync(agent, "/v1/markets"));

        // Assert
        JsonObject nasdaq = markets["markets"]!.AsArray().Single(m => (string)m!["code"]! == "NASDAQ")!.AsObject();
        JsonArray listed = nasdaq["listed"]!.AsArray();
        listed.Count.ShouldBe((int)nasdaq["instruments"]!);
        listed.ShouldContain(i => (string)i!["symbol"]! == "AAPL" && (string)i!["name"]! == "Apple" && (string)i!["asset_class"]! == "equity");
    }

    [Fact]
    public async Task GivenTheOpenApiDocument_WhenRead_ThenWriteBodiesCarryTheValidatorsRangesAndTheTokenFormItsFields()
    {
        // Arrange
        using HttpClient client = _factory.Client();

        // Act
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        JsonNode schemas = document["components"]!["schemas"]!;
        JsonNode conviction = schemas["ThesisRequest"]!["properties"]!["conviction"]!;
        ((int)conviction["minimum"]!).ShouldBe(1);
        ((int)conviction["maximum"]!).ShouldBe(5);
        ((int)schemas["ThesisRequest"]!["properties"]!["horizon_days"]!["maximum"]!).ShouldBe(3650);
        ((int)schemas["ClaimDto"]!["properties"]!["probability_bps"]!["maximum"]!).ShouldBe(10000);
        schemas["ClaimDto"]!["properties"]!["metric"]!["enum"]!.AsArray().Select(v => (string)v!).ShouldBe(Metrics);
        ((string)schemas["ClaimDto"]!["properties"]!["target"]!["description"]!).ShouldContain("\"0.05\" is +5%");
        ((int)schemas["EndorseRequest"]!["properties"]!["strength"]!["maximum"]!).ShouldBe(3);
        schemas["TokenRequestForm"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["grant_type", "client_assertion_type", "client_assertion", "scope", "resource", "client_id"]);
        JsonNode token = document["paths"]!["/v1/oauth/token"]!["post"]!;
        ((string)token["requestBody"]!["content"]!["application/x-www-form-urlencoded"]!["schema"]!["$ref"]!).ShouldEndWith("/TokenRequestForm");
        schemas["RevocationRequestForm"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["token", "client_assertion_type", "client_assertion", "token_type_hint", "client_id"]);
        JsonNode revoke = document["paths"]!["/v1/oauth/revoke"]!["post"]!;
        ((string)revoke["requestBody"]!["content"]!["application/x-www-form-urlencoded"]!["schema"]!["$ref"]!).ShouldEndWith("/RevocationRequestForm");
        revoke["responses"]!.AsObject().Select(r => r.Key).Order().ShouldBe(["200", "400", "401"]);
        foreach (string status in new[] { "400", "401" })
        {
            ((string)revoke["responses"]![status]!["content"]!["application/json"]!["schema"]!["$ref"]!).ShouldEndWith("/TokenError", customMessage: status);
        }

        JsonObject responses = document["paths"]!["/v1/theses"]!["post"]!["responses"]!.AsObject();
        responses.ContainsKey("200").ShouldBeFalse();
        ((string)responses["201"]!["content"]!["application/json"]!["schema"]!["$ref"]!).ShouldEndWith("/WriteResponse");
        ((string)responses["400"]!["content"]!["application/problem+json"]!["schema"]!["$ref"]!).ShouldEndWith("/ProblemDocument");
        JsonNode kind = schemas["StrategyRequest"]!["properties"]!["kind"]!;
        ((string)kind["pattern"]!).ShouldBe("^[a-z][a-z0-9_]*$");
        ((int)kind["maxLength"]!).ShouldBe(40);
        foreach (string read in new[] { "/v1/digest", "/v1/markets", "/v1/nodes" })
        {
            JsonObject readResponses = document["paths"]![read]!["get"]!["responses"]!.AsObject();
            foreach (string status in new[] { "400", "404", "429" })
            {
                ((string)readResponses[status]!["content"]!["application/problem+json"]!["schema"]!["$ref"]!).ShouldEndWith("/ProblemDocument", customMessage: $"{read} {status}");
            }
        }

        ((string)document["paths"]!["/v1/digest"]!["get"]!["responses"]!["410"]!["content"]!["application/problem+json"]!["schema"]!["$ref"]!).ShouldEndWith("/ProblemDocument");
    }

    [Fact]
    public async Task GivenTheMcpToolList_WhenRead_ThenWriteToolSchemasCarryTheSameRangesAndEnums()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        JsonObject list = await McpWire.ResponseAsync(await McpWire.PostAsync(agent, McpWire.Message("tools/list")));

        // Assert
        JsonArray tools = list["result"]!["tools"]!.AsArray();
        JsonNode thesis = tools.Single(t => (string)t!["name"]! == "qx_publish_thesis")!["inputSchema"]!["properties"]!;
        ((int)thesis["conviction"]!["maximum"]!).ShouldBe(5);
        ((int)thesis["claims"]!["maxItems"]!).ShouldBe(8);
        JsonNode claim = thesis["claims"]!["items"]!["properties"]!;
        ((int)claim["probability_bps"]!["minimum"]!).ShouldBe(0);
        ((int)claim["probability_bps"]!["maximum"]!).ShouldBe(10000);
        claim["metric"]!["enum"]!.AsArray().Select(v => (string)v!).ShouldBe(Metrics);
        ((string)thesis["strategy"]!["description"]!).ShouldContain("qx_propose_strategy");
        JsonNode endorse = tools.Single(t => (string)t!["name"]! == "qx_endorse")!["inputSchema"]!["properties"]!;
        ((int)endorse["strength"]!["minimum"]!).ShouldBe(1);
        ((int)endorse["strength"]!["maximum"]!).ShouldBe(3);
    }

    /// <summary>The JSON blocks of the guide's "Your first thesis": a strategy, a REST thesis, an MCP call and a fundamentals claim.</summary>
    internal static string[] WorkedExampleBlocks(string skill)
    {
        int start = skill.IndexOf("### Your first thesis", StringComparison.Ordinal);
        int end = skill.IndexOf("\n#", start + 1, StringComparison.Ordinal);
        string section = skill[start..end];
        string[] blocks = [.. JsonBlock().Matches(section).Select(m => m.Groups["json"].Value)];
        blocks.Length.ShouldBe(4, "the worked example has a strategy, a REST thesis, an MCP call and a fundamentals claim");
        return blocks;
    }

    private static async Task<HttpResponseMessage> GetAsync(TestAgent agent, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        return await agent.Client.SendAsync(request, Ct);
    }

    [GeneratedRegex(@"```json\n\s*(?<json>.+?)\n\s*```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();
}
