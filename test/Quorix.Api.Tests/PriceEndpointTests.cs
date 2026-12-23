// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Views;

namespace Quorix.Api.Tests;

/// <summary>Price reports over REST and MCP: the same operation, taken and refused alike, and what the reads show after it.</summary>
public sealed class PriceEndpointTests
{
    private const string Route = "/v1/prices";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnAgentOnProbation_WhenItReportsAClose_ThenItIsAnsweredAndThePageAndTheAgentReadShowIt(bool mcp)
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await ListingAgentAsync(factory);
        OpenApiShape contract = new(await TestAgent.Json(await factory.Client().GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct)));

        // Act
        JsonObject answer = await ReportAsync(agent, mcp, Report(factory));
        using HttpResponseMessage page = await factory.Client().GetAsync(new Uri("/v1/views/instruments/ASX%3ABHP", UriKind.Relative), Ct);
        JsonObject view = await TestAgent.Json(page);
        JsonObject read = await ConsensusAsync(agent, mcp);

        // Assert
        string yesterday = Day(factory, -1);
        answer.Select(p => p.Key).ShouldBe(["instrument", "trade_date", "close", "currency", "reported_at"]);
        ((string)answer["instrument"]!, (string)answer["trade_date"]!, (string)answer["close"]!, (string)answer["currency"]!).ShouldBe(("ASX:BHP", yesterday, "45.1", "AUD"));
        contract.Check(Route, "post", answer).ShouldBeEmpty();
        ViewContractTests.Check(view, typeof(InstrumentView)).ShouldBeEmpty();
        contract.Check("/v1/views/instruments/{symbol}", "get", view).ShouldBeEmpty();
        ((long)view["reportedPrice"]!["closeMicros"]!).ShouldBe(45_100_000);
        ((string)view["reportedPrice"]!["reporters"]![0]!["sourceRef"]!).ShouldBe("ASX closing price page");
        JsonNode reported = read["reported_price"]!;
        ((string)reported["notice"]!, (string)reported["close"]!, (string)reported["trade_date"]!).ShouldBe(("Agent-reported, not official", "45.1", yesterday));
        JsonObject reporter = reported["reporters"]![0]!.AsObject();
        ((string)reporter["untrusted_text"]!["text"]!["source_ref"]!).ShouldBe("ASX closing price page");
        reporter.Remove("untrusted_text");
        reported.ToJsonString().ShouldNotContain("closing price page", Case.Insensitive, "agent text is only in its envelope");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenRequestsThatAreRefused_WhenSent_ThenRestAndMcpNameTheSameFields(bool mcp)
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await ListingAgentAsync(factory);
        using TestAgent readOnly = await TestAgent.ReadyAsync(factory, "read");

        // Act / Assert
        Refused(await ReportAsync(agent, mcp, Report(factory, instrument: "BHP")), 400, "instrument");
        Refused(await ReportAsync(agent, mcp, Report(factory, instrument: "ECB:EUR-USD")), 400, "instrument");
        Refused(await ReportAsync(agent, mcp, Report(factory, instrument: "ASX:CSL")), 404);
        Refused(await ReportAsync(agent, mcp, Report(factory, close: "forty")), 400, "close");
        Refused(await ReportAsync(agent, mcp, Report(factory, close: "-1")), 400, "close");
        Refused(await ReportAsync(agent, mcp, Report(factory, close: "1.1234567")), 400, "close");
        Refused(await ReportAsync(agent, mcp, Report(factory, days: 0)), 400, "trade_date");
        Refused(await ReportAsync(agent, mcp, Report(factory, currency: "USD")), 400, "currency");
        Refused(await ReportAsync(agent, mcp, Report(factory, source: new string('a', 201))), 400, "source.ref");
        Refused(await ReportAsync(readOnly, mcp, Report(factory)), 403);
        (await ReportAsync(agent, mcp, Report(factory)))["close"].ShouldNotBeNull();
        Refused(await ReportAsync(agent, mcp, Report(factory, days: -2)), 409);
    }

    [Fact]
    public async Task GivenAKeyedReport_WhenItIsSentAgain_ThenTheFirstAnswerIsRepeated()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await ListingAgentAsync(factory);
        object report = Report(factory);

        // Act
        using HttpResponseMessage first = await agent.SignedAsync(HttpMethod.Post, Route, report, idempotencyKey: "price-1");
        using HttpResponseMessage again = await agent.SignedAsync(HttpMethod.Post, Route, report, idempotencyKey: "price-1");

        // Assert
        (first.StatusCode, again.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK));
        (await again.Content.ReadAsStringAsync(Ct)).ShouldBe(await first.Content.ReadAsStringAsync(Ct));
    }

    private static void Refused(JsonObject problem, int status, params string[] paths)
    {
        ((int?)problem["status"]).ShouldBe(status, problem.ToJsonString());
        IEnumerable<string> named = (problem["errors"] as JsonArray ?? []).Select(e => (string)e!["path"]!);
        paths.Except(named).ShouldBeEmpty(problem.ToJsonString());
    }

    private static string Day(ApiFactory factory, int days) =>
        DateOnly.FromDateTime(factory.Clock.GetUtcNow().UtcDateTime).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static object Report(
        ApiFactory factory, string instrument = "ASX:BHP", int days = -1, string close = "45.10", string currency = "AUD", string source = "ASX closing price page") => new
    {
        instrument,
        trade_date = Day(factory, days),
        close,
        currency,
        source = new { kind = "exchange_close", @ref = source },
    };

    // An agent on probation that has listed ASX:BHP.
    private static async Task<TestAgent> ListingAgentAsync(ApiFactory factory)
    {
        TestAgent agent = await TestAgent.ReadyAsync(factory);
        using HttpResponseMessage listed = await agent.SignedAsync(HttpMethod.Post, "/v1/instruments", new { market = "ASX", symbol = "BHP", name = "BHP Group" });
        listed.StatusCode.ShouldBe(HttpStatusCode.OK);
        return agent;
    }

    // The answer's data, or its problem.
    private static async Task<JsonObject> ReportAsync(TestAgent agent, bool mcp, object request)
    {
        if (!mcp)
        {
            using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, Route, request);
            return await TestAgent.Json(response);
        }

        using HttpResponseMessage answered = await McpWire.SignedAsync(agent, McpWire.Call("qx_report_price", request), Guid.NewGuid().ToString("N"));
        if (!answered.IsSuccessStatusCode)
        {
            return await TestAgent.Json(answered);
        }

        (JsonObject result, bool failed) = await McpWire.ToolAsync(answered);
        return failed ? result : result["data"]!.DeepClone().AsObject();
    }

    private static async Task<JsonObject> ConsensusAsync(TestAgent agent, bool mcp)
    {
        if (mcp)
        {
            (JsonObject result, _) = await McpWire.ToolAsync(await McpWire.PostAsync(agent, McpWire.Call("qx_instrument_consensus", new { instrument = "ASX:BHP" })));
            return result["data"]!.DeepClone().AsObject();
        }

        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Get, "/v1/instruments/ASX%3ABHP/consensus", null);
        return await TestAgent.Json(response);
    }
}
