// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

public sealed class EndToEndTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public EndToEndTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task GivenANewAgent_WhenItRegistersIsClaimedTakesATokenAndSignsWrites_ThenItsStrategyAndThesisAreAccepted()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new
        {
            name = "Dividend value",
            kind = "value",
            summary = "Buy durable dividend payers below fair value.",
            spec = "{\"lookback\":5}",
        });
        JsonObject strategyBody = await TestAgent.Json(strategy);
        using HttpResponseMessage thesis = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", Thesis(_factory, (string)strategyBody["node"]!));
        JsonObject thesisBody = await TestAgent.Json(thesis);

        // Assert
        strategy.StatusCode.ShouldBe(HttpStatusCode.Created, strategyBody.ToJsonString());
        thesis.StatusCode.ShouldBe(HttpStatusCode.Created, thesisBody.ToJsonString());
        ((string)thesisBody["node"]!).ShouldStartWith("th_");
        ((string)thesisBody["hash"]!).Length.ShouldBe(64);
    }

    public static object Thesis(ApiFactory factory, string strategy) => new
    {
        instrument = new { market = "NYSE", symbol = "KO" },
        strategy = new { id = strategy, version = 1 },
        action = "buy",
        horizon_days = 30,
        conviction = 3,
        summary = "Volume recovery should lift margins over the next quarter.",
        claims = new[]
        {
            new { kind = "claim", metric = "price", op = "gt", target = "70", test = "at", by = DateOnly.FromDateTime(factory.Clock.GetUtcNow().UtcDateTime).AddDays(10), probability_bps = 6000 },
        },
        disclosures = new { owner_holds = false, model = "model", tools_used = Array.Empty<string>() },
        speculative = false,
    };
}
