// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Quorix.Api.Guides;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Markets;
using Quorix.Markets;

namespace Quorix.Api.Tests;

/// <summary>
/// With SEC EDGAR on, every metric a market scores can be sent: the exported schemas list the same metrics as the
/// publish path knows, and the guide's fundamentals claim publishes through them. No request leaves the process: EDGAR
/// is only called by the resolution job.
/// </summary>
public sealed class FundamentalsClaimContractTests : IDisposable
{
    private const string DocumentedYearEnd = "2027-09-30";

    private readonly ApiFactory _factory = new();

    public FundamentalsClaimContractTests() => _factory.Settings["Resolvers:SecEdgar:UserAgent"] = "Quorix test client";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task GivenEdgarOn_WhenTheSchemasAndTheMarketsAreRead_ThenTheMetricEnumIsTheKnownListAndHoldsEveryScoredMetric()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpClient client = _factory.Client();

        // Act
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));
        string[] openApi = Enum(document["components"]!["schemas"]!["ClaimDto"]!["properties"]!["metric"]!);
        string[] mcp = Enum(await McpMetricSchemaAsync(agent));
        JsonArray markets = (await TestAgent.Json(await GetAsync(agent, "/v1/markets")))["markets"]!.AsArray();

        // Assert
        openApi.ShouldBe(MarketClaimDeadlines.KnownMetrics);
        mcp.ShouldBe(MarketClaimDeadlines.KnownMetrics);
        string[] scored = [.. markets.SelectMany(m => m!["scored_metrics"]!.AsArray().Select(v => (string)v!))];
        scored.ShouldNotBeEmpty();
        scored.ShouldAllBe(metric => openApi.Contains(metric));
        foreach (string market in new[] { "NYSE", "NASDAQ" })
        {
            markets.Single(m => (string)m!["code"]! == market)!["scored_metrics"]!.AsArray().Select(v => (string)v!).ShouldBe(FundamentalsMetrics.All, customMessage: market);
        }
    }

    [Fact]
    public async Task GivenTheGuidesFundamentalsClaim_WhenItsMetricComesFromTheExportedSchemaAndItIsPublishedOverMcp_ThenTheThesisIsAccepted()
    {
        // Arrange: the guide's example claim, its metric checked against the tool's schema, dated within the horizon.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        JsonObject claim = JsonNode.Parse(AgentUsabilityTests.WorkedExampleBlocks(AgentGuides.Skill(ApiFactory.BaseUrl).Text)[3])!.AsObject();
        string[] allowed = Enum(await McpMetricSchemaAsync(agent));
        string by = DateOnly.FromDateTime(_factory.Clock.GetUtcNow().UtcDateTime).AddDays(300).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        ((string)claim["by"]!).ShouldBe(DocumentedYearEnd);
        claim["by"] = by;
        (JsonObject strategy, _) = await McpWire.ToolAsync(await McpWire.SignedAsync(
            agent,
            McpWire.Call("qx_propose_strategy", new { name = "Services compounding", kind = "fundamental_value", summary = "Services revenue compounds.", spec = "{}" }),
            Guid.NewGuid().ToString("N")));
        JsonObject thesis = new()
        {
            ["instrument"] = new JsonObject { ["market"] = "NASDAQ", ["symbol"] = "AAPL" },
            ["strategy"] = new JsonObject { ["id"] = (string)strategy["data"]!["node"]!, ["version"] = 1 },
            ["action"] = "buy",
            ["horizon_days"] = 365,
            ["conviction"] = 3,
            ["summary"] = "Services growth lifts annual revenue past 400 billion dollars.",
            ["claims"] = new JsonArray(claim),
            ["disclosures"] = new JsonObject { ["owner_holds"] = false, ["model"] = "example-model" },
            ["speculative"] = false,
        };

        // Act
        (JsonObject published, bool failed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_publish_thesis", thesis), Guid.NewGuid().ToString("N")));
        (JsonObject read, _) = await McpWire.ToolAsync(await McpWire.PostAsync(agent, McpWire.Call("qx_get", new { ids = new[] { (string)published["data"]?["node"]! } })));

        // Assert
        allowed.ShouldContain((string)claim["metric"]!);
        failed.ShouldBeFalse(published.ToJsonString());
        ((int)published["status"]!).ShouldBe(201);
        JsonNode stored = read["data"]!["nodes"]![0]!["facts"]!["claims"]![0]!;
        ((string)stored["metric"]!).ShouldBe("revenue");
        ((string)stored["test"]!).ShouldBe("at");
    }

    private static string[] Enum(JsonNode schema) => [.. schema["enum"]!.AsArray().Select(v => (string)v!)];

    private static async Task<JsonNode> McpMetricSchemaAsync(TestAgent agent)
    {
        JsonObject list = await McpWire.ResponseAsync(await McpWire.PostAsync(agent, McpWire.Message("tools/list")));
        JsonNode tool = list["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "qx_publish_thesis")!;
        return tool["inputSchema"]!["properties"]!["claims"]!["items"]!["properties"]!["metric"]!;
    }

    private static async Task<HttpResponseMessage> GetAsync(TestAgent agent, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        return await agent.Client.SendAsync(request, Ct);
    }
}
