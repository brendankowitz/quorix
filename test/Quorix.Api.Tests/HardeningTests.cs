// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quorix.Api.Hosting;
using Quorix.Api.Idempotency;
using Quorix.Api.Security;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Infrastructure;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>Probes, pre-authentication limits, sanctions on credentials, and the edges of the write pipeline.</summary>
public sealed class HardeningTests
{
    private static readonly Uri Me = new("/v1/agents/me", UriKind.Relative);

    private static readonly string[] Probes = ["/health", "/alive", "/ready"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenProductionWithoutStorage_WhenTheProbesAreCalled_ThenLivenessIsUpAndReadinessIsDown()
    {
        // Arrange
        using NoStorageFactory factory = new();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "qxat.bogus");

        // Act
        using HttpResponseMessage health = await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);
        using HttpResponseMessage alive = await client.GetAsync(new Uri("/alive", UriKind.Relative), Ct);
        using HttpResponseMessage ready = await client.GetAsync(new Uri("/ready", UriKind.Relative), Ct);

        // Assert
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        alive.StatusCode.ShouldBe(HttpStatusCode.OK);
        ready.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("malformed-connection-string")]
    [InlineData("partial-service-uris")]
    public async Task GivenAzureStorageThatCannotBeConfigured_WhenTheHostStarts_ThenHealthIsUpReadinessIsDownAndNoSecretIsLogged(string variant)
    {
        // Arrange
        const string Secret = "SuperSecretAccountKeyValue0123456789";
        Dictionary<string, string?> settings = new() { ["Api:Storage"] = "Azure" };
        switch (variant)
        {
            case "malformed-connection-string":
                settings["Storage:ConnectionString"] = $"AccountKey={Secret};this is not a key value pair";
                break;
            case "partial-service-uris":
                settings["ConnectionStrings:tables"] = "https://acct.table.core.windows.net";
                break;
        }

        using ProductionFactory factory = new(settings);
        using HttpClient client = factory.CreateClient();

        // Act
        using HttpResponseMessage health = await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);
        using HttpResponseMessage ready = await client.GetAsync(new Uri("/ready", UriKind.Relative), Ct);
        for (int attempt = 0; attempt < 40 && !factory.Logs.Messages.Any(IsStorageError); attempt++)
        {
            await Task.Delay(25, Ct);
        }

        // Assert
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        ready.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        factory.Logs.Messages.Any(IsStorageError).ShouldBeTrue();
        factory.Logs.Messages.ShouldNotContain(m => m.Text.Contains(Secret, StringComparison.Ordinal));

        static bool IsStorageError((string Category, LogLevel Level, string Text) m) =>
            m.Category.EndsWith(nameof(StorageStartup), StringComparison.Ordinal) && m.Level == LogLevel.Error;
    }

    [Fact]
    public async Task GivenProductionWithoutStorage_WhenTheHostRuns_ThenNoBackgroundServiceLogsAnError()
    {
        // Arrange
        using NoStorageFactory factory = new();
        using HttpClient client = factory.CreateClient();

        // Act
        using HttpResponseMessage health = await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);
        for (int attempt = 0; attempt < 40 && !factory.Logs.Messages.Any(m => m.Category.EndsWith("NetworkSanctionCache", StringComparison.Ordinal)); attempt++)
        {
            await Task.Delay(25, Ct);
        }

        // Assert
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        factory.Logs.Messages.ShouldContain(m => m.Category.EndsWith("NetworkSanctionCache", StringComparison.Ordinal) && m.Level == LogLevel.Warning);
        factory.Logs.Messages.ShouldNotContain(m => m.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task GivenABlockedAndExhaustedNetwork_WhenTheProbesAreCalled_ThenTheyStillAnswer()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:AnonymousPerMinute"] = "1";
        using HttpClient blocked = factory.Client("198.51.100.7");
        using HttpClient exhausted = factory.Client("203.0.113.90");
        await ModeratorPostAsync(factory, "/v1/moderation/network-sanctions", new { network = "198.51.100.0/24", action = "block", reason_code = "abuse.test", duration_minutes = 60 }, HttpStatusCode.Created);
        (await exhausted.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct)).Dispose();

        // Act
        List<HttpStatusCode> statuses = [];
        foreach (HttpClient client in new[] { blocked, exhausted })
        {
            foreach (string probe in Probes)
            {
                for (int i = 0; i < 3; i++)
                {
                    using HttpResponseMessage response = await client.GetAsync(new Uri(probe, UriKind.Relative), Ct);
                    statuses.Add(response.StatusCode);
                }
            }
        }

        using HttpResponseMessage limited = await exhausted.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);

        // Assert
        statuses.ShouldAllBe(s => s == HttpStatusCode.OK);
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task GivenAFloodOfForgedTokens_WhenOneNetworkSendsThem_ThenItIsLimitedBeforeAuthenticationAndRepeatsAreNotReadTwice()
    {
        // Arrange
        CountingAccessTokenStore store = new(new InMemoryAccessTokenStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:CredentialedNetworkPerMinute"] = "5";
        factory.TestServices = services => services.AddSingleton<IAccessTokenStore>(store);
        using HttpClient flooder = factory.Client("198.51.100.30");
        using HttpClient repeater = factory.Client("198.51.100.31");
        string repeated = ForgedToken();

        // Act
        List<HttpStatusCode> flood = [];
        for (int i = 0; i < 8; i++)
        {
            using HttpResponseMessage response = await GetMeAsync(flooder, ForgedToken());
            flood.Add(response.StatusCode);
        }

        int floodReads = store.Reads;
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await GetMeAsync(repeater, repeated);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // Assert
        flood.Take(5).ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
        flood.Skip(5).ShouldAllBe(s => s == HttpStatusCode.TooManyRequests);
        floodReads.ShouldBe(5);
        (store.Reads - floodReads).ShouldBe(1);
    }

    [Fact]
    public async Task GivenANetworkSendingForgedTokens_WhenItPassesTheLimit_ThenTheyStopReachingStorageAndAVerifiedTokenStillWorks()
    {
        // Arrange
        CountingAccessTokenStore store = new(new InMemoryAccessTokenStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.Settings["Abuse:TokenFailures:Threshold"] = "5";
        factory.TestServices = services => services.AddSingleton<IAccessTokenStore>(store);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        using HttpResponseMessage verified = await GetMeAsync(agent.Client, agent.AccessToken!);
        int readsBefore = store.Reads;

        // Act
        List<HttpStatusCode> forged = [];
        for (int i = 0; i < 20; i++)
        {
            using HttpResponseMessage response = await GetMeAsync(agent.Client, ForgedToken());
            forged.Add(response.StatusCode);
        }

        int forgedReads = store.Reads - readsBefore;
        using HttpResponseMessage valid = await GetMeAsync(agent.Client, agent.AccessToken!);

        // Assert
        verified.StatusCode.ShouldBe(HttpStatusCode.OK);
        forged.ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
        forgedReads.ShouldBe(5);
        valid.StatusCode.ShouldBe(HttpStatusCode.OK, await valid.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenForgedTokensSpreadOverIPv6Subnets_WhenTheyShareA48_ThenTheyCountTogether()
    {
        // Arrange
        CountingAccessTokenStore store = new(new InMemoryAccessTokenStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.Settings["Abuse:TokenFailures:Threshold"] = "5";
        factory.TestServices = services => services.AddSingleton<IAccessTokenStore>(store);

        // Act: one forged token from each of 12 /64s inside 2001:db8:7::/48.
        for (int subnet = 1; subnet <= 12; subnet++)
        {
            using HttpClient client = factory.Client($"2001:db8:7:{subnet:x}::1");
            using HttpResponseMessage response = await GetMeAsync(client, ForgedToken());
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        int sameReads = store.Reads;
        using HttpClient neighbour = factory.Client("2001:db8:8::1");
        using HttpResponseMessage other = await GetMeAsync(neighbour, ForgedToken());

        // Assert
        sameReads.ShouldBe(5);
        other.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        store.Reads.ShouldBe(6);
    }

    [Fact]
    public async Task GivenANetworkDistrustedForForgedTokens_WhenItSendsMoreWithAHeader_ThenItGetsTheAnonymousBudget()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:TokenFailures:Threshold"] = "2";
        factory.Settings["Abuse:RateLimits:AnonymousPerMinute"] = "3";
        using HttpClient client = factory.Client("198.51.100.40");
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage tripping = await GetMeAsync(client, ForgedToken());
            tripping.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // Act
        List<HttpStatusCode> after = [];
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage response = await GetMeAsync(client, ForgedToken());
            after.Add(response.StatusCode);
        }

        // Assert
        after.Take(3).ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
        after.Skip(3).ShouldAllBe(s => s == HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task GivenANetworkTrippedByAnonymousFailures_WhenAValidAgentOnItCalls_ThenItIsServedUpToTheAgentLimit()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        // Five per agent: acknowledging the rules while getting ready used one.
        factory.Settings["Abuse:RateLimits:AgentPerMinute"] = "5";
        const string Shared = "203.0.113.120";
        using TestAgent agent = await TestAgent.ReadyAsync(factory, client: factory.Client(Shared));
        using HttpClient anonymous = factory.Client(Shared);
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage failed = await anonymous.GetAsync(Me, Ct);
            failed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // Act
        List<HttpStatusCode> served = [];
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage response = await GetMeAsync(agent.Client, agent.AccessToken!);
            served.Add(response.StatusCode);
        }

        using HttpResponseMessage first = await anonymous.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);
        using HttpResponseMessage second = await anonymous.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);

        // Assert
        served.ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task GivenAnAgentThatKeepsFailing_WhenItTripsTheThrottle_ThenOnlyThatAgentIsThrottled()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        const string Shared = "203.0.113.121";
        using TestAgent noisy = await TestAgent.ReadyAsync(factory, scope: "read", client: factory.Client(Shared));
        using TestAgent neighbour = await TestAgent.ReadyAsync(factory, client: factory.Client(Shared));
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage refused = await noisy.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Act
        using HttpResponseMessage noisyFirst = await GetMeAsync(noisy.Client, noisy.AccessToken!);
        using HttpResponseMessage noisySecond = await GetMeAsync(noisy.Client, noisy.AccessToken!);
        using HttpResponseMessage neighbourFirst = await GetMeAsync(neighbour.Client, neighbour.AccessToken!);
        using HttpResponseMessage neighbourSecond = await GetMeAsync(neighbour.Client, neighbour.AccessToken!);
        using HttpResponseMessage anonymous = await factory.Client(Shared).GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);

        // Assert
        (noisyFirst.StatusCode, noisySecond.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.TooManyRequests));
        (neighbourFirst.StatusCode, neighbourSecond.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK));
        anonymous.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenAModeratorEndpoint_WhenAMalformedBodyArrivesWithoutAModerator_ThenItIsRefusedBeforeTheBodyIsRead()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();
        using StringContent body = new("{not json", Encoding.UTF8, "application/json");

        // Act
        using HttpResponseMessage response = await client.PostAsync(new Uri("/v1/moderation/network-sanctions", UriKind.Relative), body, Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(200_000)]
    public async Task GivenADurationOutOfRange_WhenANetworkSanctionIsApplied_ThenTheFieldIsRefused(int minutes)
    {
        // Arrange
        using ApiFactory factory = new();

        // Act
        JsonObject body = await ModeratorPostAsync(factory, "/v1/moderation/network-sanctions", new { network = "198.51.100.0/24", action = "block", reason_code = "abuse.test", duration_minutes = minutes }, HttpStatusCode.BadRequest);

        // Assert
        body.ToJsonString().ShouldContain("duration_minutes");
    }

    [Fact]
    public void GivenTheHost_WhenKestrelIsConfigured_ThenSlowHeadersAndTricklingBodiesAreCut()
    {
        // Arrange
        using ApiFactory factory = new();

        // Act
        KestrelServerOptions kestrel = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        // Assert
        kestrel.Limits.RequestHeadersTimeout.ShouldBe(TimeSpan.FromSeconds(10));
        kestrel.Limits.MinRequestBodyDataRate.ShouldNotBeNull().BytesPerSecond.ShouldBe(4096);
        kestrel.Limits.MaxRequestBodySize.ShouldBe(BufferedBody.MaxBytes);
    }

    [Fact]
    public void GivenTheSignedWrites_WhenTheirEndpointsAreListed_ThenEachHasTheWriteRequestTimeout()
    {
        // Arrange
        using ApiFactory factory = new();

        // Act
        RouteEndpoint[] writes =
        [
            .. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(e => e.Metadata.GetMetadata<RequireSignatureAttribute>() is not null),
        ];

        // Assert
        writes.ShouldNotBeEmpty();
        writes.ShouldAllBe(e => e.Metadata.GetMetadata<RequestTimeoutAttribute>() != null && e.Metadata.GetMetadata<RequestTimeoutAttribute>()!.PolicyName == RequestTimeouts.WritePolicy);
        IdempotencyMiddleware.PendingLease.ShouldBeGreaterThanOrEqualTo(RequestTimeouts.Write * 3);
    }

    [Fact]
    public async Task GivenAKeyPendingForThreeMinutes_WhenRetried_ThenItStillConflicts()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        IIdempotencyStore store = factory.Services.GetRequiredService<IIdempotencyStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        await store.TryStartAsync(new IdempotencyRecord(NodeRef.Parse(agent.AgentId).Id, ContentHash.Of(Encoding.UTF8.GetBytes("slow")), ContentHash.Of("x"u8), now, now + IdempotencyMiddleware.PendingLease), now, Ct);
        factory.Clock.Advance(TimeSpan.FromMinutes(3));

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" }, idempotencyKey: "slow");

        // Assert
        retry.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task GivenTheSameIdempotencyKey_WhenAnAgentOfAnotherOwnerUsesIt_ThenItsRequestRunsOnItsOwn()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent first = await TestAgent.ReadyAsync(factory);
        using TestAgent second = await TestAgent.ReadyAsync(factory);
        object strategy = new { name = "Same", kind = "value", summary = "Same body.", spec = "{}" };
        using HttpResponseMessage original = await first.SignedAsync(HttpMethod.Post, "/v1/strategies", strategy, idempotencyKey: "shared-key");

        // Act
        using HttpResponseMessage other = await second.SignedAsync(HttpMethod.Post, "/v1/strategies", strategy, idempotencyKey: "shared-key");

        // Assert
        first.OwnerId.ShouldNotBe(second.OwnerId);
        original.StatusCode.ShouldBe(HttpStatusCode.Created);
        other.StatusCode.ShouldBe(HttpStatusCode.Created, await other.Content.ReadAsStringAsync(Ct));
        other.Headers.Contains(IdempotencyMiddleware.ReplayedHeader).ShouldBeFalse();
        ((string)(await TestAgent.Json(other))["node"]!).ShouldNotBe((string)(await TestAgent.Json(original))["node"]!);
    }

    [Fact]
    public async Task GivenAnAgentThatKeepsWriting_WhenEveryNthSignatureIsVerified_ThenTheSignatureCheckPurgesItsExpiredMarkers()
    {
        // Arrange
        CountingUseOnceStore store = new(new InMemoryUseOnceStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<IUseOnceStore>(store);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);

        // Act
        for (int i = 0; i < RequestSignatureMiddleware.PurgeEvery * 2; i++)
        {
            using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion });
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Assert
        store.SignaturePurges.ShouldBe(2);
    }

    [Fact]
    public async Task GivenARevokedKeyAddedAgainAtOnce_WhenATokenIssuedBeforeTheRevocationIsUsed_ThenItStaysDead()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        using TestAgent spare = await TestAgent.ReadyAsync(factory);
        string oldToken = agent.AccessToken!;
        using HttpResponseMessage second = await agent.OwnerSendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/keys", new { public_key = TestAgent.PublicKeyText(spare.Key) });
        using HttpResponseMessage revoked = await agent.OwnerSendAsync(HttpMethod.Delete, $"/v1/agents/{agent.AgentId}/keys/{agent.Thumbprint}", null);
        using HttpResponseMessage readded = await agent.OwnerSendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/keys", new { public_key = TestAgent.PublicKeyText(agent.Key) });

        // Act
        using HttpResponseMessage old = await GetMeAsync(agent.Client, oldToken);
        using HttpResponseMessage fresh = await GetMeAsync(agent.Client, await agent.TokenAsync());

        // Assert
        (second.StatusCode, revoked.StatusCode, readded.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK));
        old.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        fresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenAHandleAlreadyClaimed_WhenAnotherAgentRegistersIt_ThenItConflictsAndTheChallengeStaysUsable()
    {
        // Arrange
        using ApiFactory factory = new();
        string handle = TestAgent.Handle();
        using TestAgent holder = await TestAgent.ReadyAsync(factory, handle: handle);
        using HttpClient client = factory.Client("203.0.113.140");
        (string challenge, string solution) = await TestAgent.SolveChallengeAsync(client);

        // Act
        using HttpResponseMessage taken = await RegisterAsync(client, handle, challenge, solution);
        using HttpResponseMessage retried = await RegisterAsync(client, TestAgent.Handle(), challenge, solution);

        // Assert
        taken.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        retried.StatusCode.ShouldBe(HttpStatusCode.Created, await retried.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAKeyStampedLaterThanItsTokenByAnotherReplica_WhenTheTokenIsUsed_ThenClockSkewPlaysNoPart()
    {
        // Arrange: the replica that added the key ran an hour ahead of the one that issued the token; the
        // token is bound to the key's incarnation, not to the times.
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        string token = await agent.TokenAsync();
        DateTimeOffset issuedAt = factory.Clock.GetUtcNow();
        IAgentStore agents = factory.Services.GetRequiredService<IAgentStore>();
        Versioned<Agent> stored = (await agents.GetAsync(NodeRef.Parse(agent.AgentId).Id, Ct))!;
        Agent restamped = stored.Value with { PublicKeys = [.. stored.Value.PublicKeys.Select(k => k with { AddedAt = issuedAt + TimeSpan.FromHours(1) })] };
        (await agents.UpdateAsync(restamped, stored.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);

        // Act
        using HttpResponseMessage me = await GetMeAsync(agent.Client, token);

        // Assert
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenABanRecordedOnlyInEnforcementHistory_WhenTheAgentUsesAnExistingToken_ThenItIsRefused(bool ownerBan)
    {
        // Arrange: the ban is in the history, but the agent row was never updated (the tier still reads active).
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        DateTimeOffset now = factory.Clock.GetUtcNow();
        NodeRef subject = ownerBan ? new NodeRef(NodeType.Owner, agent.OwnerId) : NodeRef.Parse(agent.AgentId);
        EnforcementAction ban = new(QxId.Create(now, 2, RandomNumberGenerator.GetInt32(4096)), subject, ownerBan ? SanctionStep.OwnerBan : SanctionStep.AgentBan, "abuse.test", [], DecisionMaker.Human, [], now.AddSeconds(-1), null, AppealState.None, null);
        (await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(ban, Ct)).ShouldBe(WriteOutcome.Created);

        // Act
        using HttpResponseMessage me = await GetMeAsync(agent.Client, agent.AccessToken!);

        // Assert
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenABannedAgent_WhenItUsesItsTokenOrAsksForANewOne_ThenBothAreRefused()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        IAgentStore agents = factory.Services.GetRequiredService<IAgentStore>();
        QxId id = NodeRef.Parse(agent.AgentId).Id;
        Versioned<Agent> stored = (await agents.GetAsync(id, Ct))!;
        (await agents.UpdateAsync(stored.Value with { Tier = TrustTier.Banned }, stored.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);

        // Act
        using HttpResponseMessage me = await GetMeAsync(agent.Client, agent.AccessToken!);
        using HttpResponseMessage token = await agent.RequestTokenAsync();
        JsonObject body = await TestAgent.Json(token);

        // Assert
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        token.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)body["error"]!).ShouldBe("invalid_client");
    }

    [Fact]
    public async Task GivenAnAgentBanInForce_WhenItAsksForAToken_ThenItIsRefused()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await SanctionAsync(factory, agent, SanctionStep.AgentBan);

        // Act
        using HttpResponseMessage token = await agent.RequestTokenAsync();

        // Assert
        token.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)(await TestAgent.Json(token))["error"]!).ShouldBe("invalid_client");
    }

    [Fact]
    public async Task GivenASuspendedAgent_WhenItAsksForTokensAndWrites_ThenItGetsReadOnlyTokensAndItsWritesAreRefused()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        string writeToken = agent.AccessToken!;
        await SanctionAsync(factory, agent, SanctionStep.Suspension);

        // Act
        using HttpResponseMessage defaulted = await agent.RequestTokenAsync();
        JsonObject defaultedBody = await TestAgent.Json(defaulted);
        using HttpResponseMessage explicitWrite = await agent.RequestTokenAsync(scope: "read write:content");
        JsonObject explicitBody = await TestAgent.Json(explicitWrite);
        agent.AccessToken = writeToken;
        using HttpResponseMessage write = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });

        // Assert
        defaulted.StatusCode.ShouldBe(HttpStatusCode.OK, defaultedBody.ToJsonString());
        ((string)defaultedBody["scope"]!).ShouldBe("read");
        explicitWrite.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)explicitBody["error"]!).ShouldBe("invalid_scope");
        write.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GivenASuspensionRecordedOnlyInEnforcementHistory_WhenTheAgentReadsItself_ThenItSeesTheEffectiveTier()
    {
        // Arrange: the agent row still says the stored tier; only the history holds the suspension.
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await SanctionAsync(factory, agent, SanctionStep.Suspension);

        // Act
        using HttpResponseMessage response = await GetMeAsync(agent.Client, agent.AccessToken!);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        ((string)body["tier"]!).ShouldBe(nameof(TrustTier.Suspended));
    }

    [Fact]
    public async Task GivenASuspendedAgentWithAWriteTokenFromBefore_WhenItAcknowledgesTheRules_ThenItIsRefusedAsSuspended()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        await SanctionAsync(factory, agent, SanctionStep.Suspension);

        // Act: the token still carries write scope, but the agent's standing has changed.
        using HttpResponseMessage acknowledge = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion });
        JsonObject body = await TestAgent.Json(acknowledge);

        // Assert
        acknowledge.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body.ToJsonString());
        ((string)body["code"]!).ShouldBe("suspended");
    }

    [Fact]
    public async Task GivenNoConfiguredInstance_WhenTheHostStartsOnStorage_ThenItLeasesOneBecomesReadyAndWrites()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings.Remove("Api:InstanceId");
        using HttpClient client = factory.Client();

        // Act
        HttpStatusCode ready = HttpStatusCode.ServiceUnavailable;
        for (int attempt = 0; attempt < 100 && ready != HttpStatusCode.OK; attempt++)
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri("/ready", UriKind.Relative), Ct);
            ready = response.StatusCode;
            if (ready != HttpStatusCode.OK)
            {
                await Task.Delay(50, Ct);
            }
        }

        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        using HttpResponseMessage write = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });

        // Assert
        ready.ShouldBe(HttpStatusCode.OK);
        write.StatusCode.ShouldBe(HttpStatusCode.Created, await write.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenALeasedInstance_WhenTheHostStops_ThenTheSlotIsHeldThroughTheDrainAndReleasedAfter()
    {
        // Arrange
        RecordingInstanceSlotStore store = new(new InMemoryInstanceSlotStore(new InMemoryDatabase()));
        DrainProbe probe = new();
        await using ApiFactory factory = new();
        factory.Settings.Remove("Api:InstanceId");
        factory.TestServices = services =>
        {
            services.AddSingleton<IInstanceSlotStore>(store);

            // Registered first, so stopped last, after the slot service and the server: it sees the lease as
            // the drain ends.
            services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(probe));
        };
        using (HttpClient client = factory.Client())
        {
            for (int attempt = 0; attempt < 100 && !await IsReadyAsync(client); attempt++)
            {
                await Task.Delay(50, Ct);
            }
        }

        probe.Leaser = factory.Services.GetRequiredService<InstanceSlotLeaser>();
        probe.Leaser.IsHolding.ShouldBeTrue();
        DateTimeOffset stoppedAt = factory.Clock.GetUtcNow();

        // Act
        await factory.DisposeAsync();

        // Assert
        probe.HeldWhileStopping.ShouldBe(true);
        probe.Leaser.IsHolding.ShouldBeFalse();
        store.Renewals.ShouldNotBeEmpty();
        store.Renewals[^1].ShouldBe(stoppedAt + InstanceSlotLeaser.SafetyMargin);
    }

    private static string ForgedToken() =>
        AccessTokens.Prefix + QxId.Create(DateTimeOffset.UtcNow, 1, RandomNumberGenerator.GetInt32(4096)) + "." + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static async Task<HttpResponseMessage> GetMeAsync(HttpClient client, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Me);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient client, string handle, string challenge, string solution) =>
        client.PostAsJsonAsync("/v1/agents/register", new
        {
            handle,
            public_key = TestAgent.PublicKeyText(TestAgent.NewKey()),
            model = new { name = "model", provider = "provider", version = "1" },
            challenge,
            solution,
        }, Ct);

    private static async Task SanctionAsync(ApiFactory factory, TestAgent agent, SanctionStep step)
    {
        DateTimeOffset now = factory.Clock.GetUtcNow();
        NodeRef subject = NodeRef.Parse(agent.AgentId);
        EnforcementAction action = new(QxId.Create(now, 2, RandomNumberGenerator.GetInt32(4096)), subject, step, "abuse.test", [], DecisionMaker.Human, [], now.AddSeconds(-1), now.AddDays(1), AppealState.None, null);
        (await factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
    }

    private static async Task<JsonObject> ModeratorPostAsync(ApiFactory factory, string path, object body, HttpStatusCode expected)
    {
        using HttpClient moderator = factory.Client("203.0.113.200");
        moderator.DefaultRequestHeaders.Add(ApiFactory.ModeratorHeader, QxId.Create(DateTimeOffset.UtcNow, 9, 1).ToString());
        using HttpResponseMessage response = await moderator.PostAsJsonAsync(path, body, Ct);
        JsonObject json = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(expected, json.ToJsonString());
        return json;
    }

    /// <summary>Production with no storage, no instance and no connection strings: only the probes can answer.</summary>
    private sealed class NoStorageFactory : WebApplicationFactory<Program>
    {
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>()));
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }
    }

    /// <summary>Production with only <paramref name="settings"/> configured.</summary>
    private sealed class ProductionFactory(Dictionary<string, string?> settings) : WebApplicationFactory<Program>
    {
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(settings));
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }
    }

    private static async Task<bool> IsReadyAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync(new Uri("/ready", UriKind.Relative), Ct);
        return response.StatusCode == HttpStatusCode.OK;
    }

    /// <summary>A hosted service that notes, as it stops, whether this process still holds its ID instance.</summary>
    private sealed class DrainProbe : IHostedService
    {
        public InstanceSlotLeaser? Leaser { get; set; }

        public bool? HeldWhileStopping { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            // The test host may stop its services more than once; the first stop is the drain.
            HeldWhileStopping ??= Leaser?.IsHolding;
            return Task.CompletedTask;
        }
    }
}
