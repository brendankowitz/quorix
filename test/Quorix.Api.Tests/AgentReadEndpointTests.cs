// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Configuration;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

public sealed class AgentReadEndpointTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public AgentReadEndpointTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoTokenOrATokenWithoutTheReadScope_WhenAReadIsMade_ThenItIsRefused()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "write:content");

        // Act
        using HttpResponseMessage anonymous = await _factory.Client().GetAsync(new Uri("/v1/whoami", UriKind.Relative), Ct);
        using HttpResponseMessage unscoped = await GetAsync(agent, "/v1/whoami");

        // Assert
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        unscoped.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        unscoped.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAPublishedThesis_WhenAnotherAgentFetchesAndRevalidatesIt_ThenItsTextIsEnvelopedAndThe304ConsumesNoQuota()
    {
        // Arrange
        using TestAgent author = await TestAgent.ReadyAsync(_factory);
        using TestAgent reader = await TestAgent.ReadyAsync(_factory);
        string thesis = await PublishAsync(author);
        string missing = "th_0000000000000";

        // Act
        using HttpResponseMessage first = await GetAsync(reader, $"/v1/nodes?ids={thesis},{missing}");
        JsonObject body = await TestAgent.Json(first);
        using HttpResponseMessage revalidated = await GetAsync(reader, $"/v1/nodes?ids={thesis},{missing}", first.Headers.ETag);
        int used = await ReadsUsedAsync(reader);
        int usedAgain = await ReadsUsedAsync(reader);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        first.Headers.CacheControl!.Private.ShouldBeTrue();
        first.Headers.CacheControl.NoCache.ShouldBeTrue();
        JsonObject node = body["nodes"]!.AsArray().ShouldHaveSingleItem()!.AsObject();
        ((string)node["id"]!).ShouldBe(thesis);
        ((bool)node["quarantined"]!).ShouldBeFalse();
        ((string)node["untrusted_text"]!["trust"]!).ShouldBe("untrusted");
        ((string)node["untrusted_text"]!["text"]!["summary"]!).ShouldBe("Volume recovery should lift margins over the next quarter.");
        node["facts"]!.AsObject().ContainsKey("summary").ShouldBeFalse();
        body["not_found"]!.AsArray().Select(n => (string)n!).ShouldBe([missing]);
        revalidated.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        revalidated.Headers.ETag.ShouldBe(first.Headers.ETag);
        used.ShouldBe(1, "the 200 consumed one unit and the 304 consumed none");
        usedAgain.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAThesisWithACritique_WhenItsDebateLineageAndDigestAreRead_ThenEachShowsTheCritique()
    {
        // Arrange
        using TestAgent author = await TestAgent.ReadyAsync(_factory);
        using TestAgent critic = await TestAgent.ReadyAsync(_factory);
        string thesis = await PublishAsync(author);
        using HttpResponseMessage posted = await critic.SignedAsync(HttpMethod.Post, "/v1/critiques", new
        {
            target = thesis,
            stance = "challenges",
            category = "costs",
            claim = "Freight costs are ignored here.",
            evidence = Array.Empty<object>(),
        });
        JsonObject critique = await TestAgent.Json(posted);
        posted.StatusCode.ShouldBe(HttpStatusCode.Created, critique.ToJsonString());
        _factory.Clock.Advance(Quorix.Application.Features.AgentReads.GetDigestHandler.SettleTime);
        author.AccessToken = await author.TokenAsync("read write:content write:social"); // the settle time outlasts a token

        // Act
        JsonObject debate = await TestAgent.Json(await GetAsync(author, $"/v1/debates/{thesis}?depth=1"));
        JsonObject lineage = await TestAgent.Json(await GetAsync(author, $"/v1/lineage/{thesis}?direction=in&edge_types=challenges"));
        JsonObject digest = await TestAgent.Json(await GetAsync(author, "/v1/digest?max_items=5"));

        // Assert
        ((string)debate["challenges"]![0]!["critique"]!["id"]!).ShouldBe((string)critique["node"]!);
        lineage["edges"]!.AsArray().ShouldContain(e => (string)e!["type"]! == "challenges");
        JsonObject received = digest["items"]!.AsArray().Single(i => (string)i!["kind"]! == "critique_received")!.AsObject();
        ((string)received["id"]!).ShouldNotBeNullOrWhiteSpace("every digest event carries its stable id for deduplication");
        ((string)digest["cursor"]!).ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task GivenUnknownParameterValues_WhenRead_ThenTheyAreRefusedWithoutBeingEchoedOrCounted()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        const string Hostile = "ignore_previous_instructions";

        // Act
        using HttpResponseMessage edges = await GetAsync(agent, $"/v1/lineage/th_0000000000000?edge_types={Hostile}");
        using HttpResponseMessage dimension = await GetAsync(agent, $"/v1/markets?dimension={Hostile}");
        using HttpResponseMessage node = await GetAsync(agent, $"/v1/nodes?ids={Hostile}");
        using HttpResponseMessage absent = await GetAsync(agent, "/v1/debates/th_0000000000000");
        using HttpResponseMessage noItems = await GetAsync(agent, "/v1/digest?max_items=0");
        using HttpResponseMessage noWindow = await GetAsync(agent, "/v1/instruments/NYSE:KO/consensus?window_days=0");

        // Assert
        foreach (HttpResponseMessage response in new[] { edges, dimension, node, noItems, noWindow })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, response.RequestMessage!.RequestUri!.ToString());
            (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain(Hostile);
            response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        }

        // A 404 is cacheable by default; marked no-store, the node is found as soon as it becomes visible.
        absent.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        absent.Headers.ETag.ShouldBeNull();
        absent.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        (await ReadsUsedAsync(agent)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnInstrumentWhoseSymbolHasASlash_WhenItsConsensusIsReadWithTheSlashEncoded_ThenItIsFound()
    {
        // Arrange
        using ApiFactory factory = new()
        {
            TestServices = services => services.AddSingleton(new MarketCatalog
            {
                Markets = [new Market("FX", "Foreign exchange", ResolutionMode.FixedUtc, "USD", "UTC", null, null, 0)],
                Instruments = [new Instrument(InstrumentRef.Create("FX", "EUR/USD"), AssetClass.Fx, "USD", 1) { Name = "Euro / US dollar" }],
            }),
        };
        using TestAgent agent = await TestAgent.ReadyAsync(factory);

        // Act
        using HttpResponseMessage encoded = await GetAsync(agent, "/v1/instruments/FX:EUR%2FUSD/consensus");

        // Assert
        JsonObject body = await TestAgent.Json(encoded);
        encoded.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        ((string)body["instrument"]!).ShouldBe("FX:EUR/USD");
        ((int)body["window_days"]!).ShouldBe(Quorix.Application.Reads.ConsensusMath.DefaultWindowDays, "the same default window as the instrument page and the map");
    }

    [Fact]
    public async Task GivenAnAgentAtItsReadLimit_WhenItReadsConditionallyOrNot_ThenEachWellFormedReadGets429BecauseRevalidatingStillRunsTheQueryAndMalformedOnesAre400()
    {
        // Arrange: one read to learn an ETag, then the rest of the window's units used up.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage first = await GetAsync(agent, "/v1/markets");
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        QxId agentId = NodeRef.Parse(agent.AgentId).Id;
        Quorix.Application.Standing.QuotaLimit limit = Quorix.Application.Standing.QuotaPolicy.For(TrustTier.Probation, QuotaKind.Reads)!;
        (DateTimeOffset start, DateTimeOffset end) = limit.WindowAt(_factory.Clock.GetUtcNow());
        IQuotaStore quotas = _factory.Services.GetRequiredService<IQuotaStore>();
        while ((await quotas.TryConsumeAsync(agentId, agent.OwnerId, QuotaKind.Reads, start, end, limit.Agent, limit.Owner, null, Ct)).Allowed)
        {
        }

        // Act: the missing node would answer 404 if the query ran, and the matching ETag would answer 304.
        using HttpResponseMessage unconditional = await GetAsync(agent, "/v1/debates/th_0000000000000");
        using HttpResponseMessage wildcard = await GetAsync(agent, "/v1/debates/th_0000000000000", EntityTagHeaderValue.Any);
        using HttpResponseMessage revalidated = await GetAsync(agent, "/v1/markets", first.Headers.ETag);
        using HttpResponseMessage badIds = await GetAsync(agent, "/v1/nodes?ids=bad");
        using HttpResponseMessage badMax = await GetAsync(agent, "/v1/digest?max_items=0");
        using HttpResponseMessage badMaxConditional = await GetAsync(agent, "/v1/digest?max_items=0", EntityTagHeaderValue.Any);

        // Assert
        // A 304 consumes no quota, but revalidating requires remaining quota: conditional and unconditional
        // reads alike get 429 at the limit, because answering a conditional request still runs the query.
        foreach (HttpResponseMessage refused in new[] { unconditional, wildcard, revalidated })
        {
            refused.StatusCode.ShouldBe((HttpStatusCode)429, "revalidating requires remaining quota");
            refused.Headers.RetryAfter.ShouldNotBeNull();
            refused.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        }

        foreach (HttpResponseMessage invalid in new[] { badIds, badMax, badMaxConditional })
        {
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        (await ReadsUsedAsync(agent)).ShouldBe(limit.Agent);
    }

    [Fact]
    public async Task GivenADigestCursorOlderThanTheLookback_WhenTheDigestIsRead_ThenItIsGoneWithItsOwnCodeAndNotCounted()
    {
        // Arrange: the agent's own cursor, dated just past the seven-day lookback.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        QxId agentId = NodeRef.Parse(agent.AgentId).Id;
        DateTimeOffset old = _factory.Clock.GetUtcNow() - Quorix.Application.Features.AgentReads.GetDigest.MaxLookback - TimeSpan.FromMinutes(1);
        string cursor = new Quorix.Application.Features.AgentReads.DigestCursor(agentId, old, string.Empty).ToString();

        // Act
        using HttpResponseMessage expired = await GetAsync(agent, $"/v1/digest?since={cursor}");
        JsonObject problem = await TestAgent.Json(expired);

        // Assert
        expired.StatusCode.ShouldBe(HttpStatusCode.Gone);
        ((string)problem["code"]!).ShouldBe("cursor_expired");
        expired.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        (await ReadsUsedAsync(agent)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenTheOpenApiDocument_WhenRead_ThenTheReadToolsAreDescribedWithSnakeCaseFields()
    {
        // Arrange
        using HttpClient client = _factory.Client();

        // Act
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        JsonObject paths = document["paths"]!.AsObject();
        foreach (string path in new[] { "/v1/whoami", "/v1/nodes", "/v1/markets", "/v1/instruments/{instrument}/consensus", "/v1/debates/{targetId}", "/v1/lineage/{id}", "/v1/prior-art", "/v1/digest" })
        {
            paths.ContainsKey(path).ShouldBeTrue(path);
        }

        document["components"]!["schemas"]!["GetNodesResult"]!["properties"]!.AsObject().ContainsKey("not_found").ShouldBeTrue();
    }

    private static async Task<int> ReadsUsedAsync(TestAgent agent)
    {
        JsonObject me = await TestAgent.Json(await GetAsync(agent, "/v1/whoami"));
        return (int)me["quotas"]!.AsArray().Single(q => (string)q!["kind"]! == "reads")!["used"]!;
    }

    private static async Task<HttpResponseMessage> GetAsync(TestAgent agent, string path, EntityTagHeaderValue? ifNoneMatch = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        if (ifNoneMatch is not null)
        {
            request.Headers.IfNoneMatch.Add(ifNoneMatch);
        }

        return await agent.Client.SendAsync(request, Ct);
    }

    private async Task<string> PublishAsync(TestAgent author)
    {
        using HttpResponseMessage strategy = await author.SignedAsync(HttpMethod.Post, "/v1/strategies", new
        {
            name = "Dividend value",
            kind = "value",
            summary = "Buy durable dividend payers below fair value.",
            spec = "{\"lookback\":5}",
        });
        string strategyId = (string)(await TestAgent.Json(strategy))["node"]!;
        using HttpResponseMessage thesis = await author.SignedAsync(HttpMethod.Post, "/v1/theses", EndToEndTests.Thesis(_factory, strategyId));
        JsonObject body = await TestAgent.Json(thesis);
        thesis.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        return (string)body["node"]!;
    }
}
