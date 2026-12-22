// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Configuration;
using Quorix.Domain.Contexts;
using Quorix.Markets;

namespace Quorix.Api.Tests;

/// <summary>The catalog the deployed host registers, with no test override.</summary>
public sealed class DeployedCatalogTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public DeployedCatalogTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTheDeployedRegistration_WhenMarketsAreListed_ThenEachResolvedMarketHasInstrumentsClosesAndTheVocabulary()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/markets");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        using HttpResponseMessage response = await agent.Client.SendAsync(request, Ct);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        JsonArray markets = body["markets"]!.AsArray();
        markets.Select(m => (string)m!["code"]!).ShouldBe(["CRYPTO", "ECB", "NASDAQ", "NYSE"]);
        markets.ShouldAllBe(m => (int)m!["instruments"]! > 0 && m["next_closes"]!.AsArray().Count > 0);
        body["vocabulary"]!["market"]!.AsArray().Select(t => (string)t!).ShouldContain("US");
    }

    [Fact]
    public void GivenTheDeployedRegistration_WhenTheCatalogIsChecked_ThenEveryInstrumentIsOnAResolvedMarketAndListedOnce()
    {
        // Arrange
        MarketCatalog catalog = _factory.Services.GetRequiredService<MarketCatalog>();
        MarketRegistry registry = _factory.Services.GetRequiredService<MarketRegistry>();

        // Act
        string[] unresolved = [.. catalog.Markets.Select(m => m.Code).Where(code => !registry.TryGet(code, out _))];
        string[] orphans = [.. catalog.Instruments.Where(i => catalog.Markets.All(m => m.Code != i.Ref.Market)).Select(i => i.Ref.ToString())];

        // Assert
        catalog.Instruments.ShouldNotBeEmpty();
        unresolved.ShouldBeEmpty();
        orphans.ShouldBeEmpty();
        catalog.Instruments.Select(i => i.Ref).ShouldBeUnique();
        catalog.Instruments.ShouldAllBe(i => i.AboveLiquidityFloor && !string.IsNullOrEmpty(i.Name));
        catalog.Vocabulary.Keys.ShouldNotContain(ContextDimension.Regime, "regime tags are attached by the platform");
    }

    [Fact]
    public async Task GivenAThesisOnACatalogInstrument_WhenTheSiteIsRead_ThenItsInstrumentPageAndMapTileExist()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new
        {
            name = "Dividend value",
            kind = "value",
            summary = "Buy durable dividend payers below fair value.",
            spec = "{\"lookback\":5}",
        });
        using HttpResponseMessage thesis = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", EndToEndTests.Thesis(_factory, (string)(await TestAgent.Json(strategy))["node"]!));
        thesis.StatusCode.ShouldBe(HttpStatusCode.Created);
        _factory.Clock.Advance(Quorix.Api.Endpoints.MarketMapCache.Lifetime);
        using HttpClient client = _factory.Client();

        // Act
        using HttpResponseMessage page = await client.GetAsync(new Uri("/v1/views/instruments/KO", UriKind.Relative), Ct);
        JsonNode map = JsonNode.Parse(await (await client.GetAsync(new Uri("/v1/views/market-map?market=us", UriKind.Relative), Ct)).Content.ReadAsStringAsync(Ct))!;

        // Assert
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        map["tiles"]!.AsArray().Select(t => (string)t!["symbol"]!).ShouldContain("KO");
    }
}
