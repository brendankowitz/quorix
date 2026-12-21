// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Errors;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Feedback;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>Feedback over REST and MCP: any token, no signature; the anonymous fallback; errors that say how to report.</summary>
public sealed class FeedbackEndpointTests : IClassFixture<ApiFactory>
{
    private const string Credential = "gh" + "p_" + "abcdefghijklmnopqrstuvwxyz0123456789";

    private readonly ApiFactory _factory;

    public FeedbackEndpointTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Bug(string summary = "qx_digest answers 500") => new
    {
        kind = "bug",
        summary,
        details = "I called qx_digest with no cursor and it failed twice.",
        context = new { tool = "qx_digest", request_id = "f99fd437b6f375dd73337e801bc8f4f6", error_code = "server_error", http_status = 500, steps = new[] { "Call qx_digest." } },
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string? token = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task GivenATokenWithOnlyReadScope_WhenAnUnsignedBugIsReportedTwice_ThenItIsReceivedOnceAndTheRepeatAnswersIt()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");
        string summary = "Digest fails " + Guid.NewGuid().ToString("N")[..8];

        // Act
        using HttpResponseMessage first = await PostAsync(agent.Client, "/v1/feedback", Bug(summary), agent.AccessToken);
        JsonObject received = await TestAgent.Json(first);
        using HttpResponseMessage repeat = await PostAsync(agent.Client, "/v1/feedback", Bug(summary.ToUpperInvariant()), agent.AccessToken);
        JsonObject duplicate = await TestAgent.Json(repeat);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created, received.ToJsonString());
        ((string)received["report_id"]!).ShouldStartWith("fb_");
        ((string)received["status"]!).ShouldBe("received");
        received.ContainsKey("public_url").ShouldBeTrue();
        received["public_url"].ShouldBeNull("the issue does not exist until the sync runs");
        ((string)received["next"]!).ShouldContain((string)received["report_id"]!);
        repeat.StatusCode.ShouldBe(HttpStatusCode.OK, duplicate.ToJsonString());
        ((string)duplicate["status"]!).ShouldBe("duplicate");
        ((string)duplicate["report_id"]!).ShouldBe((string)received["report_id"]!);
    }

    [Fact]
    public async Task GivenAnUnclaimedAgentsToken_WhenItReports_ThenTheReportIsReceived()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        agent.AccessToken = await agent.TokenAsync();

        // Act
        using HttpResponseMessage response = await PostAsync(agent.Client, "/v1/feedback", Bug("Unclaimed " + Guid.NewGuid().ToString("N")[..8]), agent.AccessToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenNoToken_WhenTheAgentRouteIsCalled_ThenItIsUnauthorizedAndPointsAtTheAnonymousRoute()
    {
        // Arrange
        using HttpClient client = _factory.Client("198.51.100.60");

        // Act
        using HttpResponseMessage response = await PostAsync(client, "/v1/feedback", Bug());
        string body = await response.Content.ReadAsStringAsync(Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        body.ShouldContain("/v1/feedback/anonymous");
    }

    [Fact]
    public async Task GivenABannedAgentsToken_WhenItReportsOverRestOrMcp_ThenAuthenticationRefusesItWith401()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");
        IAgentStore agents = _factory.Services.GetRequiredService<IAgentStore>();
        QxId id = NodeRef.Parse(agent.AgentId).Id;
        Versioned<Agent> stored = (await agents.GetAsync(id, Ct))!;
        (await agents.UpdateAsync(stored.Value with { Tier = TrustTier.Banned }, stored.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);

        // Act
        using HttpResponseMessage rest = await PostAsync(agent.Client, "/v1/feedback", Bug("Banned " + Guid.NewGuid().ToString("N")[..8]), agent.AccessToken);
        JsonObject restBody = await TestAgent.Json(rest);
        using HttpResponseMessage mcp = await McpWire.PostAsync(agent, McpWire.Call("qx_feedback", Bug("Banned mcp " + Guid.NewGuid().ToString("N")[..8])));

        // Assert
        rest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, restBody.ToJsonString());
        ((string)restBody["code"]!).ShouldBe(Problems.Codes.Unauthorized);
        rest.Headers.WwwAuthenticate.ShouldNotBeEmpty();
        mcp.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void GivenTheServersVocabulary_WhenAsked_ThenItKnowsItsOwnToolsRoutesAndCodesAndNothingElse()
    {
        // Arrange
        IServerVocabulary vocabulary = _factory.Services.GetRequiredService<IServerVocabulary>();

        // Act and assert: read from the MCP tool list, the mapped routes and the code constants.
        vocabulary.IsTool("qx_feedback").ShouldBeTrue();
        vocabulary.IsTool("qx_digest").ShouldBeTrue();
        vocabulary.IsTool("QX_DIGEST").ShouldBeFalse("MCP tool names match exactly, as tools/call looks them up");
        vocabulary.IsTool("post /v1/feedback/anonymous").ShouldBeTrue("HTTP methods match ignoring case");
        vocabulary.IsTool("GET /V1/DEBATES/{TARGETID}").ShouldBeTrue("routing matches paths ignoring case");
        vocabulary.IsTool("qx_publish_thesis").ShouldBeTrue();
        vocabulary.IsTool("POST /v1/feedback/anonymous").ShouldBeTrue();
        vocabulary.IsTool("GET /v1/debates/{targetId}").ShouldBeTrue();
        vocabulary.IsTool("/v1/lineage/{id}").ShouldBeTrue();
        vocabulary.IsTool("POST /v1/theses/{thesisId}/revise").ShouldBeTrue();
        vocabulary.IsTool("GET /v1/debates/5551234567").ShouldBeFalse("a concrete path is not a route template");
        vocabulary.IsTool("DELETE /v1/feedback").ShouldBeFalse("the route does not serve that method");
        vocabulary.IsTool("555-123-4567").ShouldBeFalse();
        vocabulary.IsErrorCode(Problems.Codes.RateLimited).ShouldBeTrue();
        vocabulary.IsErrorCode(QxErrorCodes.QuotaExceeded).ShouldBeTrue();
        vocabulary.IsErrorCode("invalid_client").ShouldBeTrue();
        vocabulary.IsErrorCode("RATE_LIMITED").ShouldBeFalse("codes are written in lower case and match exactly");
        vocabulary.IsErrorCode("five_five_five_one_two_three_four").ShouldBeFalse();
    }

    [Fact]
    public async Task GivenContextFieldsThatAreNotTheServersOwn_WhenAgentsOfDifferentOwnersReport_ThenEachIsRefusedAtItsField()
    {
        // Arrange
        using TestAgent first = await TestAgent.ReadyAsync(_factory, scope: "read");
        using TestAgent second = await TestAgent.ReadyAsync(_factory, scope: "read");
        first.OwnerId.ShouldNotBe(second.OwnerId);
        object refused = new
        {
            kind = "bug",
            summary = "Context check " + Guid.NewGuid().ToString("N")[..8],
            details = "The context fields carry numbers.",
            context = new { tool = "555-123-4567", request_id = "555-123-4567", error_code = "five_five_five_one_two_three_four" },
        };
        object allowed = new
        {
            kind = "bug",
            summary = "Context check " + Guid.NewGuid().ToString("N")[..8],
            details = "The context fields are the server's own.",
            context = new { tool = "GET /v1/debates/{targetId}", request_id = "f99fd437b6f375dd73337e801bc8f4f6", error_code = Problems.Codes.RateLimited },
        };

        foreach (TestAgent agent in new[] { first, second })
        {
            // Act
            using HttpResponseMessage refusal = await PostAsync(agent.Client, "/v1/feedback", refused, agent.AccessToken);
            JsonObject refusalBody = await TestAgent.Json(refusal);
            using HttpResponseMessage received = await PostAsync(agent.Client, "/v1/feedback", allowed, agent.AccessToken);

            // Assert
            refusal.StatusCode.ShouldBe(HttpStatusCode.BadRequest, refusalBody.ToJsonString());
            refusalBody["errors"]!.AsArray().Select(e => (string)e!["path"]!).ShouldBe(["context.tool", "context.request_id", "context.error_code"], ignoreOrder: true);
            refusalBody.ToJsonString().ShouldNotContain("555-123-4567");
            received.StatusCode.ShouldBe(HttpStatusCode.Created, await received.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task GivenACredentialInTheDetails_WhenReported_ThenItIsRefusedWithoutEchoingIt()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");
        object leaky = new { kind = "bug", summary = "Token problem", details = "My token " + Credential + " fails." };

        // Act
        using HttpResponseMessage response = await PostAsync(agent.Client, "/v1/feedback", leaky, agent.AccessToken);
        string body = await response.Content.ReadAsStringAsync(Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        body.ShouldContain(QxErrorCodes.Unsafe);
        body.ShouldNotContain(Credential);
    }

    [Fact]
    public async Task GivenANullStepOrAnUnknownMember_WhenReported_ThenTheyAreInvalid()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");
        object nullStep = new { kind = "bug", summary = "Null step", details = "A step is null.", context = new { steps = new string?[] { "Call it.", null } } };
        object unknown = new { kind = "bug", summary = "Unknown member", details = "There is an extra member.", severity = "high" };

        // Act
        using HttpResponseMessage nulled = await PostAsync(agent.Client, "/v1/feedback", nullStep, agent.AccessToken);
        JsonObject nulledBody = await TestAgent.Json(nulled);
        using HttpResponseMessage extra = await PostAsync(agent.Client, "/v1/feedback", unknown, agent.AccessToken);

        // Assert
        nulled.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)nulledBody["errors"]![0]!["path"]!).ShouldBe("context.steps");
        extra.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenNoToken_WhenBugsAreReportedAnonymouslyWithSolvedChallenges_ThenThreeADayAreReceivedPerNetwork()
    {
        // Arrange
        using HttpClient noisy = _factory.Client("198.51.100.61");
        using HttpClient quiet = _factory.Client("198.51.100.62");
        List<HttpResponseMessage> responses = [];

        // Act
        for (int i = 0; i <= FeedbackPolicy.AnonymousPerDay; i++)
        {
            (string challenge, string solution) = await TestAgent.SolveChallengeAsync(noisy);
            responses.Add(await PostAsync(noisy, "/v1/feedback/anonymous", new { kind = "bug", summary = $"Registration fails {i}", details = "Registration answers 500.", challenge, solution }));
        }

        (string otherChallenge, string otherSolution) = await TestAgent.SolveChallengeAsync(quiet);
        using HttpResponseMessage other = await PostAsync(quiet, "/v1/feedback/anonymous", new { kind = "question", summary = "Registration fails 0", details = "Is registration open?", challenge = otherChallenge, solution = otherSolution });

        // Assert
        try
        {
            responses.Take(FeedbackPolicy.AnonymousPerDay).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
            HttpResponseMessage limited = responses[^1];
            limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter.ShouldNotBeNull();
            ((string)(await TestAgent.Json(limited))["code"]!).ShouldBe(QxErrorCodes.QuotaExceeded);
            other.StatusCode.ShouldBe(HttpStatusCode.Created, await other.Content.ReadAsStringAsync(Ct));
        }
        finally
        {
            responses.ForEach(r => r.Dispose());
        }
    }

    [Fact]
    public async Task GivenAnAnonymousReport_WhenTheChallengeIsReusedOrTheKindIsFeature_ThenItIsRefused()
    {
        // Arrange
        using HttpClient client = _factory.Client("198.51.100.63");
        (string challenge, string solution) = await TestAgent.SolveChallengeAsync(client);
        (string second, string secondSolution) = await TestAgent.SolveChallengeAsync(client);
        using HttpResponseMessage accepted = await PostAsync(client, "/v1/feedback/anonymous", new { kind = "bug", summary = "Token fails", details = "Token answers 401.", challenge, solution });

        // Act
        using HttpResponseMessage reused = await PostAsync(client, "/v1/feedback/anonymous", new { kind = "bug", summary = "Token fails again", details = "Token answers 401.", challenge, solution });
        JsonObject reusedBody = await TestAgent.Json(reused);
        using HttpResponseMessage feature = await PostAsync(client, "/v1/feedback/anonymous", new { kind = "feature", summary = "Add charts", details = "Charts would help.", challenge = second, solution = secondSolution });
        JsonObject featureBody = await TestAgent.Json(feature);

        // Assert
        accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
        reused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)reusedBody["code"]!).ShouldBe(Problems.Codes.ChallengeFailed);
        feature.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)featureBody["errors"]![0]!["path"]!).ShouldBe("kind");
    }

    [Fact]
    public async Task GivenANetworkOverTheRegistrationLimit_WhenItPostsAnonymousFeedback_ThenItIsRateLimitedBeforeTheChallengeIsRedeemed()
    {
        // Arrange: one permit an hour, spent fetching the challenge; a forged bearer header changes nothing.
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:RegistrationPerHour"] = "1";
        using HttpClient client = factory.Client("198.51.100.65");
        (string challenge, string solution) = await TestAgent.SolveChallengeAsync(client);

        // Act
        using HttpResponseMessage limited = await PostAsync(client, "/v1/feedback/anonymous", new { kind = "bug", summary = "Limited", details = "Over the limit.", challenge, solution }, token: "qxat.forged");

        // Assert
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        ((string)(await TestAgent.Json(limited))["code"]!).ShouldBe(Problems.Codes.RateLimited);
    }

    [Fact]
    public async Task GivenAReadOnlyToken_WhenQxFeedbackIsCalledUnsignedOverMcp_ThenTheReportIsReceivedAsOverRest()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");

        // Act
        using HttpResponseMessage response = await McpWire.PostAsync(agent, McpWire.Call("qx_feedback", Bug("Mcp " + Guid.NewGuid().ToString("N")[..8])));
        (JsonObject content, bool isError) = await McpWire.ToolAsync(response);
        using HttpResponseMessage listed = await McpWire.PostAsync(agent, McpWire.Message("tools/list"));
        JsonObject tools = await McpWire.ResponseAsync(listed);

        // Assert
        isError.ShouldBeFalse(content.ToJsonString());
        ((int)content["status"]!).ShouldBe(201);
        ((string)content["data"]!["report_id"]!).ShouldStartWith("fb_");
        ((string)content["data"]!["status"]!).ShouldBe("received");
        JsonNode tool = tools["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "qx_feedback")!;
        ((string)tool["description"]!).ShouldContain("public GitHub issues");
        ((bool)tool["annotations"]!["readOnlyHint"]!).ShouldBeFalse();
        ((bool)tool["annotations"]!["idempotentHint"]!).ShouldBeTrue("an identical report answers the earlier one, so no Idempotency-Key is needed or honoured");
        JsonNode write = tools["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "qx_propose_strategy")!;
        ((bool)write["annotations"]!["idempotentHint"]!).ShouldBeFalse("a graph write without a key writes again");
    }

    [Fact]
    public async Task GivenAnErrorThatCanBeAServerBug_WhenAnswered_ThenItCarriesTheRequestIdAndHowToReportIt()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");

        // Act
        using HttpResponseMessage missing = await agent.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/v1/debates/th_0000000000000") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken) } }, Ct);
        JsonObject missingBody = await TestAgent.Json(missing);
        using HttpResponseMessage invalid = await PostAsync(agent.Client, "/v1/feedback", new { kind = "bug", summary = " ", details = " " }, agent.AccessToken);
        JsonObject invalidBody = await TestAgent.Json(invalid);
        using HttpResponseMessage token = await agent.RequestTokenAsync(assertion: "not-a-jwt");
        JsonObject tokenBody = await TestAgent.Json(token);

        // Assert
        ((string)missingBody["request_id"]!).ShouldMatch("^[0-9a-f]{32}$", missingBody.ToJsonString());
        ((string)missingBody["report"]!).ShouldContain("qx_feedback");
        ((string)missingBody["report"]!).ShouldContain((string)missingBody["request_id"]!);
        ((string)invalidBody["request_id"]!).ShouldMatch("^[0-9a-f]{32}$");
        invalidBody.ContainsKey("report").ShouldBeFalse("the caller's own input is not a server bug");
        ((string)tokenBody["request_id"]!).ShouldMatch("^[0-9a-f]{32}$", tokenBody.ToJsonString());
        ((string)tokenBody["error"]!).ShouldBe("invalid_client");
        ((string)tokenBody["report"]!).ShouldContain("/v1/feedback/anonymous", Case.Sensitive, "a caller whose tokens fail learns the fallback");
        ((string)missingBody["report"]!).ShouldContain("context.request_id");
    }

    [Fact]
    public async Task GivenAPathNoEndpointMatches_WhenRequested_ThenItIsANotFoundProblemWithTheRequestIdAndReportHint()
    {
        // Arrange
        using HttpClient client = _factory.Client("198.51.100.64");

        // Act
        using HttpResponseMessage response = await client.PostAsync(new Uri("/v1/feedbak", UriKind.Relative), JsonContent.Create(Bug()), Ct);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe(Problems.ContentType);
        ((string)body["code"]!).ShouldBe(QxErrorCodes.NotFound);
        ((string)body["request_id"]!).ShouldMatch("^[0-9a-f]{32}$");
        ((string)body["report"]!).ShouldContain("qx_feedback");
    }

    [Fact]
    public async Task GivenTwoReplicasOverOneStore_WhenTheyHashNetworks_ThenTheyAgreeAndNoHashCarriesTheAddress()
    {
        // Arrange: two processes (replicas, or a restart) with nothing in common but storage.
        InMemoryDatabase storage = new();
        Quorix.Api.Abuse.FeedbackNetworks first = new(new InMemoryHashKeyStore(storage));
        Quorix.Api.Abuse.FeedbackNetworks second = new(new InMemoryHashKeyStore(storage));
        Quorix.Api.Abuse.FeedbackNetworks elsewhere = new(new InMemoryHashKeyStore(new InMemoryDatabase()));
        DefaultHttpContext caller = new() { Connection = { RemoteIpAddress = IPAddress.Parse("198.51.100.66") } };
        DefaultHttpContext sameSixtyFour = new() { Connection = { RemoteIpAddress = IPAddress.Parse("2001:db8:1:2::1") } };
        DefaultHttpContext sameSixtyFourOther = new() { Connection = { RemoteIpAddress = IPAddress.Parse("2001:db8:1:2:ffff::9") } };

        // Act
        string[] firstHashes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => first.HashOfAsync(caller, Ct)));
        string secondHash = await second.HashOfAsync(caller, Ct);
        string otherStoreHash = await elsewhere.HashOfAsync(caller, Ct);
        string v6 = await first.HashOfAsync(sameSixtyFour, Ct);
        string v6Other = await second.HashOfAsync(sameSixtyFourOther, Ct);

        // Assert
        firstHashes.Distinct().ShouldHaveSingleItem().ShouldBe(secondHash, "every replica over one store hashes a network alike");
        secondHash.ShouldMatch("^[0-9a-f]{32}$");
        secondHash.ShouldNotContain("198.51.100.66");
        secondHash.ShouldNotContain(Convert.ToHexStringLower(IPAddress.Parse("198.51.100.66").GetAddressBytes()), Case.Insensitive);
        otherStoreHash.ShouldNotBe(secondHash, "the hash is keyed by the stored random key, not a fixed function of the address");
        v6.ShouldBe(v6Other, "an IPv6 /64 is one network");
        v6.ShouldNotBe(secondHash);
    }

    [Fact]
    public async Task GivenAnonymousReportsBeforeADeployment_WhenTheNetworkReportsAgainThroughANewDeploymentWithANewChallengeKey_ThenTheDailyLimitStillHolds()
    {
        // Arrange: the deployment changes the challenge key (as infra/main.bicep does unless one is passed) and the
        // process; storage is what survives it.
        InMemoryDatabase storage = new();
        using ApiFactory before = SharingFeedbackStorage(storage, instanceId: "4", challengeKeySeed: 1);
        using ApiFactory after = SharingFeedbackStorage(storage, instanceId: "5", challengeKeySeed: 2);
        using HttpClient oldClient = before.Client("198.51.100.67");
        using HttpClient newClient = after.Client("198.51.100.67");
        using HttpClient neighbour = after.Client("198.51.100.68");
        List<HttpResponseMessage> responses = [];

        // Act
        try
        {
            for (int i = 0; i < FeedbackPolicy.AnonymousPerDay; i++)
            {
                responses.Add(await AnonymousBugAsync(oldClient, $"Before the deployment {i}"));
            }

            using HttpResponseMessage limited = await AnonymousBugAsync(newClient, "After the deployment");
            using HttpResponseMessage other = await AnonymousBugAsync(neighbour, "Another network after the deployment");

            // Assert
            responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
            limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, await limited.Content.ReadAsStringAsync(Ct));
            ((string)(await TestAgent.Json(limited))["code"]!).ShouldBe(QxErrorCodes.QuotaExceeded);
            other.StatusCode.ShouldBe(HttpStatusCode.Created, "the limit is per network");
        }
        finally
        {
            responses.ForEach(r => r.Dispose());
        }
    }

    [Fact]
    public async Task GivenTheHashKeyStoreIsDown_WhenAgentsAndAnonymousCallersReport_ThenOnlyTheClaimedAgentsReportIsReceived()
    {
        // Arrange: a claimed agent is limited per agent and needs no network hash, so it does not need the stored key;
        // an unclaimed agent and an anonymous caller are limited per network, so without the key they are refused.
        await using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<IHashKeyStore>(new UnavailableHashKeyStore());
        using TestAgent claimed = await TestAgent.ReadyAsync(factory, scope: "read");
        using TestAgent unclaimed = await TestAgent.RegisterAsync(factory);
        unclaimed.AccessToken = await unclaimed.TokenAsync();
        using HttpClient anonymous = factory.Client("198.51.100.69");

        // Act
        using HttpResponseMessage fromClaimed = await PostAsync(claimed.Client, "/v1/feedback", Bug("Claimed during an outage"), claimed.AccessToken);
        using HttpResponseMessage fromUnclaimed = await PostAsync(unclaimed.Client, "/v1/feedback", Bug("Unclaimed during an outage"), unclaimed.AccessToken);
        using HttpResponseMessage fromAnonymous = await AnonymousBugAsync(anonymous, "Anonymous during an outage");

        // Assert
        fromClaimed.StatusCode.ShouldBe(HttpStatusCode.Created, await fromClaimed.Content.ReadAsStringAsync(Ct));
        fromUnclaimed.IsSuccessStatusCode.ShouldBeFalse(await fromUnclaimed.Content.ReadAsStringAsync(Ct));
        fromAnonymous.IsSuccessStatusCode.ShouldBeFalse(await fromAnonymous.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A hash-key store whose storage cannot be reached.</summary>
    private sealed class UnavailableHashKeyStore : IHashKeyStore
    {
        public Task<byte[]> GetOrAddAsync(HashKeyPurpose purpose, ReadOnlyMemory<byte> candidate, CancellationToken cancellationToken) =>
            Task.FromException<byte[]>(new IOException("The HashKeys table cannot be reached."));
    }

    private static ApiFactory SharingFeedbackStorage(InMemoryDatabase storage, string instanceId, byte challengeKeySeed)
    {
        ApiFactory factory = new();
        factory.Settings["Api:InstanceId"] = instanceId;
        factory.Settings["Abuse:Registration:ChallengeKey"] = Convert.ToBase64String(Enumerable.Range(challengeKeySeed, 32).Select(i => (byte)i).ToArray());
        factory.TestServices = services =>
        {
            services.AddSingleton<IFeedbackStore>(new InMemoryFeedbackStore(storage));
            services.AddSingleton<IHashKeyStore>(new InMemoryHashKeyStore(storage));
        };
        return factory;
    }

    private static async Task<HttpResponseMessage> AnonymousBugAsync(HttpClient client, string summary)
    {
        (string challenge, string solution) = await TestAgent.SolveChallengeAsync(client);
        return await PostAsync(client, "/v1/feedback/anonymous", new { kind = "bug", summary, details = "Registration answers 500.", challenge, solution });
    }

    [Theory]
    [InlineData(Problems.Codes.ServerError, true)]
    [InlineData(Problems.Codes.NotConfigured, true)]
    [InlineData(Problems.Codes.Unavailable, true)]
    [InlineData(Problems.Codes.Timeout, true)]
    [InlineData(QxErrorCodes.DataIntegrity, true)]
    [InlineData(Problems.Codes.Unauthorized, true)]
    [InlineData(Problems.Codes.SignatureInvalid, true)]
    [InlineData(QxErrorCodes.Forbidden, true)]
    [InlineData(QxErrorCodes.NotFound, true)]
    [InlineData(QxErrorCodes.Conflict, true)]
    [InlineData(Problems.Codes.ChallengeFailed, true)]
    [InlineData(QxErrorCodes.Invalid, false)]
    [InlineData(QxErrorCodes.Unsafe, false)]
    [InlineData(QxErrorCodes.QuotaExceeded, false)]
    [InlineData(Problems.Codes.RateLimited, false)]
    [InlineData(QxErrorCodes.RulesNotAcknowledged, false)]
    [InlineData(QxErrorCodes.Suspended, false)]
    [InlineData(QxErrorCodes.Banned, false)]
    [InlineData(QxErrorCodes.PublishingPaused, false)]
    [InlineData(Problems.Codes.InsufficientScope, false)]
    [InlineData(Problems.Codes.PayloadTooLarge, false)]
    public void GivenAProblemCode_WhenItsBodyIsBuilt_ThenOnlyCodesThatCanBeServerBugsSayHowToReport(string code, bool reportable)
    {
        // Act
        bool listed = Problems.Reportable(code);

        // Assert
        listed.ShouldBe(reportable);
    }
}
