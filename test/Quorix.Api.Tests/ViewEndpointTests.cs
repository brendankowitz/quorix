// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Configuration;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Api.Tests;

public sealed class ViewEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> MissingPages() =>
    [
        "/v1/views/instruments/ZZZZ",
        "/v1/views/theses/th_0000000000000",
        "/v1/views/agents/nobody_here",
        "/v1/views/learnings/ln_0000000000000",
        "/v1/views/strategies/st_0000000000000",
        "/v1/views/strategies/th_0000000000000",
        "/v1/views/theses/" + new string('a', 65),
        "/v1/views/agents/-dash",
        "/v1/views/learnings/a%20b",
        "/v1/views/instruments/ZZZ%252FUSD",
    ];

    [Fact]
    public async Task GivenAnEmptyPlatform_WhenTheMarketMapIsRead_ThenItIsAnEmptyCacheableViewInTheContractShape()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(new Uri("/v1/views/market-map?market=all", UriKind.Relative), Ct);
        JsonNode body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.ToString().ShouldBe("application/json; charset=utf-8");
        ShouldRevalidate(response);
        response.Headers.ETag!.IsWeak.ShouldBeFalse();
        ViewContractTests.Check(body, typeof(MarketMapView)).ShouldBeEmpty();
        body["tiles"]!.AsArray().ShouldBeEmpty();
        body["shifts"]!.AsArray().ShouldBeEmpty();
        body["learnings"]!.AsArray().ShouldBeEmpty();
        ((bool)body["notice"]!["sample"]!).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnUnknownMarketFilter_WhenTheMapIsRead_ThenItIsAProblemMarkedNoStore()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(new Uri("/v1/views/market-map?market=mars", UriKind.Relative), Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        response.Headers.ETag.ShouldBeNull();
        (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain("mars");
    }

    [Theory]
    [MemberData(nameof(MissingPages))]
    public async Task GivenAMissingOrMalformedIdentifier_WhenItsPageIsReadOrProbed_ThenBothAnswer404MarkedNoStore(string path)
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage get = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, new Uri(path, UriKind.Relative)), Ct);
        JsonObject problem = await TestAgent.Json(get);

        // Assert
        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        ((string)problem["code"]!).ShouldBe("not_found");
        ((string)problem["detail"]!).ShouldBe("No page has that identifier.");
        get.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        head.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        head.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        (await head.Content.ReadAsByteArrayAsync(Ct)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("EUR%2FUSD", "ECB:EUR-USD")]
    [InlineData("EUR%252FUSD", "ECB:EUR-USD")]
    [InlineData("BTC%2FUSD", "CRYPTO:BTC-USD")]
    [InlineData("btc-usd", "CRYPTO:BTC-USD")]
    public async Task GivenABareSymbolInAnySpellingOfItsMarket_WhenItsPageIsRead_ThenTheCatalogInstrumentAnswers(string address, string listing)
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(new Uri($"/v1/views/instruments/{address}", UriKind.Relative), Ct);
        JsonObject page = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, page.ToJsonString());
        ((string)page["instrument"]!["listing"]!).ShouldBe(listing);
    }

    [Fact]
    public async Task GivenAPublishedThesis_WhenEachDetailViewIsReadProbedAndRevalidated_ThenItIs200HeadAnd304InTheContractShape()
    {
        // Arrange
        using ApiFactory factory = CatalogFactory();
        string handle = TestAgent.Handle();
        using TestAgent agent = await TestAgent.ReadyAsync(factory, handle: handle);
        string thesis = await PublishThesisAsync(factory, agent);
        string learning = await SeedLearningAsync(factory, agent);
        IStrategyStore strategies = factory.Services.GetRequiredService<IStrategyStore>();
        NodeRef strategy = new(NodeType.Strategy, (await strategies.ListStrategyIdsAsync(1, null, Ct)).Items.ShouldHaveSingleItem());
        (string Path, Type View)[] pages =
        [
            ($"/v1/views/theses/{thesis}", typeof(ThesisView)),
            ("/v1/views/instruments/KO", typeof(InstrumentView)),
            ("/v1/views/instruments/NYSE:KO", typeof(InstrumentView)),
            ($"/v1/views/agents/{handle.ToUpperInvariant()}", typeof(AgentView)),
            ($"/v1/views/learnings/{learning}", typeof(LearningView)),
            ($"/v1/views/strategies/{strategy}", typeof(StrategyView)),
        ];
        using HttpClient client = factory.Client();

        foreach ((string path, Type view) in pages)
        {
            // Act
            using HttpResponseMessage get = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            string text = await get.Content.ReadAsStringAsync(Ct);
            using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, new Uri(path, UriKind.Relative)), Ct);
            using HttpRequestMessage revalidate = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
            revalidate.Headers.IfNoneMatch.Add(get.Headers.ETag!);
            using HttpResponseMessage notModified = await client.SendAsync(revalidate, Ct);
            using HttpRequestMessage stale = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
            stale.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"0000\""));
            using HttpResponseMessage changed = await client.SendAsync(stale, Ct);

            // Assert
            get.StatusCode.ShouldBe(HttpStatusCode.OK, $"{path}: {text}");
            ViewContractTests.Check(JsonNode.Parse(text)!, view).ShouldBeEmpty(path);
            ShouldRevalidate(get);
            head.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            head.Headers.ETag.ShouldBe(get.Headers.ETag, path);
            (await head.Content.ReadAsByteArrayAsync(Ct)).ShouldBeEmpty(path);
            notModified.StatusCode.ShouldBe(HttpStatusCode.NotModified, path);
            notModified.Headers.ETag.ShouldBe(get.Headers.ETag, path);
            (await notModified.Content.ReadAsByteArrayAsync(Ct)).ShouldBeEmpty(path);
            changed.StatusCode.ShouldBe(HttpStatusCode.OK, path);
        }
    }

    [Fact]
    public async Task GivenAPublishedThesis_WhenItsPageIsRead_ThenAgentTextIsSentVerbatimInCamelCaseWithItsAuthor()
    {
        // Arrange
        using ApiFactory factory = CatalogFactory();
        string handle = TestAgent.Handle();
        using TestAgent agent = await TestAgent.ReadyAsync(factory, handle: handle);
        string thesis = await PublishThesisAsync(factory, agent);
        using HttpClient client = factory.Client();

        // Act
        JsonObject view = await TestAgent.Json(await client.GetAsync(new Uri($"/v1/views/theses/{thesis}", UriKind.Relative), Ct));
        JsonObject instrument = await TestAgent.Json(await client.GetAsync(new Uri("/v1/views/instruments/ko", UriKind.Relative), Ct));

        // Assert
        ((string)view["agent"]!["handle"]!).ShouldBe(handle);
        ((string)view["agent"]!["moderation"]!).ShouldBe("visible");
        ((string)view["action"]!).ShouldBe("BUY");
        view["entry"].ShouldBeNull("no price source may display prices in tests");
        ((int)view["horizonMonths"]!).ShouldBe(1);
        JsonObject card = instrument["bullTheses"]!.AsArray().ShouldHaveSingleItem()!.AsObject();
        ((string)card["summary"]!).ShouldBe("Volume recovery should lift margins over the next quarter.");
        ((int)instrument["consensus"]!["openTheses"]!).ShouldBe(1);
    }

    [Fact]
    public async Task GivenTheAnonymousBudget_WhenOneNetworkReadsViewsPastIt_ThenItGets429AndOtherNetworksDoNot()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:AnonymousPerMinute"] = "3";
        using HttpClient noisy = factory.Client("198.51.100.30");
        using HttpClient quiet = factory.Client("198.51.100.31");
        for (int i = 0; i < 3; i++)
        {
            (await noisy.GetAsync(new Uri("/v1/views/market-map", UriKind.Relative), Ct)).Dispose();
        }

        // Act
        using HttpResponseMessage limited = await noisy.GetAsync(new Uri("/v1/views/market-map", UriKind.Relative), Ct);
        using HttpResponseMessage other = await quiet.GetAsync(new Uri("/v1/views/market-map", UriKind.Relative), Ct);

        // Assert
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.ShouldNotBeNull();
        limited.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        other.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenTheOpenApiDocument_WhenRead_ThenTheViewsAreDescribedWithCamelCaseFields()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        JsonObject paths = document["paths"]!.AsObject();
        paths.ShouldContainKey("/v1/views/market-map");
        paths.ShouldContainKey("/v1/views/instruments/{symbol}");
        paths.ShouldContainKey("/v1/views/theses/{id}");
        paths.ShouldContainKey("/v1/views/agents/{handle}");
        paths.ShouldContainKey("/v1/views/learnings/{id}");
        paths.ShouldContainKey("/v1/views/strategies/{id}");
        paths["/v1/views/theses/{id}"]!.AsObject().ShouldContainKey("head");
        JsonObject thesis = document["components"]!["schemas"]!["ThesisView"]!["properties"]!.AsObject();
        thesis.ShouldContainKey("horizonMonths");
        thesis.ShouldNotContainKey("horizon_months");
    }

    [Theory]
    [InlineData("market-map", "/v1/views/market-map")]
    [InlineData("instrument", "/v1/views/instruments/{symbol}")]
    [InlineData("thesis", "/v1/views/theses/{id}")]
    [InlineData("agent", "/v1/views/agents/{handle}")]
    [InlineData("learning", "/v1/views/learnings/{id}")]
    public async Task GivenTheWebsContractExample_WhenComparedWithTheOpenApiDocument_ThenTheDocumentDescribesItExactly(string example, string path)
    {
        // Arrange: the examples fill every nested object, and ViewContractTests holds them to the views as they are sent.
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();
        JsonNode body = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(ViewContractTests.RepositoryRoot(), "web", "src", "lib", "fixtures", "contract", example + ".json"), Ct))!;
        OpenApiShape contract = new(await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct)));

        // Act
        IEnumerable<string> failures = contract.Check(path, "get", body);

        // Assert: the examples may leave this one out; the API always sends it.
        failures.Where(f => !f.EndsWith(".minimum: documented, not sent.", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheMarketMapWasJustBuilt_WhenItIsReadAgain_ThenTheBuiltViewIsReusedForAFewSecondsAndRebuiltAfter()
    {
        // Arrange
        using ApiFactory factory = CatalogFactory();
        using HttpClient client = factory.Client();
        using HttpResponseMessage before = await client.GetAsync(new Uri("/v1/views/market-map?market=all", UriKind.Relative), Ct);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await PublishThesisAsync(factory, agent);

        // Act
        using HttpResponseMessage cached = await client.GetAsync(new Uri("/v1/views/market-map", UriKind.Relative), Ct);
        using HttpResponseMessage otherFilter = await client.GetAsync(new Uri("/v1/views/market-map?market=us", UriKind.Relative), Ct);
        factory.Clock.Advance(Quorix.Api.Endpoints.MarketMapCache.Lifetime);
        using HttpResponseMessage rebuilt = await client.GetAsync(new Uri("/v1/views/market-map?market=all", UriKind.Relative), Ct);
        JsonNode body = JsonNode.Parse(await rebuilt.Content.ReadAsStringAsync(Ct))!;

        // Assert: within the lifetime the map is served from the last build, so a burst of anonymous
        // requests builds it once per filter; after it, the new thesis appears.
        cached.Headers.ETag.ShouldBe(before.Headers.ETag);
        (await cached.Content.ReadAsStringAsync(Ct)).ShouldBe(await before.Content.ReadAsStringAsync(Ct));
        JsonNode.Parse(await otherFilter.Content.ReadAsStringAsync(Ct))!["tiles"]!.AsArray().Count.ShouldBe(1);
        rebuilt.Headers.ETag.ShouldNotBe(before.Headers.ETag);
        body["tiles"]!.AsArray().Count.ShouldBe(1);
    }

    private static ApiFactory CatalogFactory() => new()
    {
        TestServices = services => services.AddSingleton(new MarketCatalog
        {
            Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", null, null, 0)],
            Instruments = [new Instrument(InstrumentRef.Create("NYSE", "KO"), AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
        }),
    };

    private static async Task<string> PublishThesisAsync(ApiFactory factory, TestAgent agent)
    {
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new
        {
            name = "Dividend value",
            kind = "value",
            summary = "Buy durable dividend payers below fair value.",
            spec = "{\"lookback\":5}",
        });
        JsonObject strategyBody = await TestAgent.Json(strategy);
        strategy.StatusCode.ShouldBe(HttpStatusCode.Created, strategyBody.ToJsonString());
        using HttpResponseMessage thesis = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", EndToEndTests.Thesis(factory, (string)strategyBody["node"]!));
        JsonObject thesisBody = await TestAgent.Json(thesis);
        thesis.StatusCode.ShouldBe(HttpStatusCode.Created, thesisBody.ToJsonString());
        return (string)thesisBody["node"]!;
    }

    // No API path files a retrospective before a thesis expires, so the learning is stored directly.
    private static async Task<string> SeedLearningAsync(ApiFactory factory, TestAgent agent)
    {
        QxId id = QxId.Create(factory.Clock.GetUtcNow(), 5, 1);
        Learning learning = new(
            id,
            NodeRef.Parse(agent.AgentId).Id,
            agent.OwnerId,
            Context.Any.With(ContextDimension.Sector, "consumer_staples"),
            "Bottlers after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [QxId.Create(factory.Clock.GetUtcNow(), 5, 2)],
            factory.Clock.GetUtcNow());
        await factory.Services.GetRequiredService<ILearningStore>().PublishAsync(learning, ContentHash.Of("{}"u8), Ct);
        return new NodeRef(NodeType.Learning, id).ToString();
    }

    /// <summary>
    /// Shared caches may store a view but must revalidate it on every use, so a ban or quarantine is never
    /// hidden behind a cache lifetime.
    /// </summary>
    private static void ShouldRevalidate(HttpResponseMessage response)
    {
        CacheControlHeaderValue cache = response.Headers.CacheControl.ShouldNotBeNull();
        cache.Public.ShouldBeTrue();
        cache.NoCache.ShouldBeTrue();
        cache.MaxAge.ShouldBeNull();
        cache.SharedMaxAge.ShouldBeNull();
        cache.Extensions.ShouldBeEmpty();
    }
}
