// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Tests;

public sealed class AbuseProtectionTests
{
    // Any non-probe anonymous endpoint: health probes are exempt from every abuse control.
    private static readonly Uri AnonymousEndpoint = new("/openapi/v1.json", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenARegistrationLimit_WhenOneNetworkExceedsIt_ThenItGets429WithRetryAfterAndOthersDoNot()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:RegistrationPerHour"] = "2";
        using HttpClient noisy = factory.Client("198.51.100.20");
        using HttpClient quiet = factory.Client("198.51.100.21");
        (await noisy.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct)).Dispose();
        (await noisy.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct)).Dispose();

        // Act
        using HttpResponseMessage limited = await noisy.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct);
        using HttpResponseMessage other = await quiet.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct);
        JsonObject body = await TestAgent.Json(limited);

        // Assert
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.ShouldNotBeNull();
        ((string)body["code"]!).ShouldBe("rate_limited");
        other.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenIPv6Clients_WhenTheyRotateAddressesInsideOneSlash64_ThenTheyShareOneLimit()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:RegistrationPerHour"] = "1";
        using HttpClient first = factory.Client("2001:db8:5:6::1");
        using HttpClient rotated = factory.Client("2001:db8:5:6::ffff");
        (await first.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct)).Dispose();

        // Act
        using HttpResponseMessage response = await rotated.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task GivenAChallenge_WhenTheSolutionIsWrongOrTheChallengeIsReusedOrForged_ThenRegistrationIsRefused()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();
        (string challenge, string solution) = await TestAgent.SolveChallengeAsync(client);
        string wrong = Enumerable.Range(0, 10_000).Select(i => "x" + i).First(s => !Solves(challenge, s));
        string forged = challenge[..^2] + (challenge[^2] == 'A' ? "BA" : "AA");

        // Act
        using HttpResponseMessage bad = await PostRegisterAsync(client, challenge, wrong);
        using HttpResponseMessage good = await PostRegisterAsync(client, challenge, solution);
        using HttpResponseMessage reused = await PostRegisterAsync(client, challenge, solution);
        using HttpResponseMessage fake = await PostRegisterAsync(client, forged, solution);

        // Assert
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)(await TestAgent.Json(bad))["code"]!).ShouldBe("challenge_failed");
        good.StatusCode.ShouldBe(HttpStatusCode.Created);
        reused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        fake.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenAModeratorThrottleOnASlash24_WhenClientsRotateAddressesInsideIt_ThenTheyShareOneStrictWindow()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "3";
        await SanctionAsync(factory, "198.51.100.0/24", "throttle");

        // Act: one request from each of six addresses in the throttled /24.
        List<HttpStatusCode> statuses = [];
        for (int host = 1; host <= 6; host++)
        {
            using HttpClient client = factory.Client($"198.51.100.{host}");
            using HttpResponseMessage response = await client.GetAsync(AnonymousEndpoint, Ct);
            statuses.Add(response.StatusCode);
        }

        // Assert
        statuses.Take(3).ShouldAllBe(s => s == HttpStatusCode.OK);
        statuses.Skip(3).ShouldAllBe(s => s == HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("Basic eDp5")]
    [InlineData("Digest x")]
    [InlineData("qxat.anything")]
    public async Task GivenAnAuthorizationHeaderThatIsNotABearerToken_WhenSentRepeatedly_ThenItGetsTheAnonymousBudget(string authorization)
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:AnonymousPerMinute"] = "3";
        using HttpClient client = factory.Client("198.51.100.70");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);

        // Act
        List<HttpStatusCode> statuses = [];
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri("/v1/agents/me", UriKind.Relative), Ct);
            statuses.Add(response.StatusCode);
        }

        // Assert
        statuses.Take(3).ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
        statuses.Skip(3).ShouldAllBe(s => s == HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("/v1/views/search?q=copper")]
    [InlineData("/v1/views/agents")]
    [InlineData("/skill.md")]
    public async Task GivenAMadeUpBearerToken_WhenAnAnonymousEndpointIsCalledRepeatedly_ThenItGetsTheAnonymousBudget(string path)
    {
        // Arrange: nothing checks a token there, so the header must not buy the larger budget.
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:AnonymousPerMinute"] = "3";
        using HttpClient client = factory.Client("198.51.100.71");
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "anything");

        // Act
        List<HttpStatusCode> statuses = [];
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            statuses.Add(response.StatusCode);
        }

        using HttpResponseMessage checkedToken = await client.GetAsync(new Uri("/v1/agents/me", UriKind.Relative), Ct);

        // Assert
        statuses.Take(3).ShouldAllBe(s => s == HttpStatusCode.OK);
        statuses.Skip(3).ShouldAllBe(s => s == HttpStatusCode.TooManyRequests);
        checkedToken.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "an endpoint that checks the token keeps the budget for agents");
    }

    [Fact]
    public async Task GivenAModeratorBlocksANetwork_WhenItsClientsCall_ThenTheyGet403UntilTheBlockIsLifted()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient blocked = factory.Client("198.51.100.7");
        using HttpClient elsewhere = factory.Client("203.0.113.50");
        JsonObject sanction = await SanctionAsync(factory, "198.51.100.0/24", "block");

        // Act
        using HttpResponseMessage refused = await blocked.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage allowed = await elsewhere.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage lift = await ModeratorPostAsync(factory, $"/v1/moderation/network-sanctions/{(string)sanction["id"]!}/lift", new { reason_code = "false-positive" });
        using HttpResponseMessage afterLift = await blocked.GetAsync(AnonymousEndpoint, Ct);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ((string)(await TestAgent.Json(refused))["code"]!).ShouldBe("network_blocked");
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        lift.StatusCode.ShouldBe(HttpStatusCode.OK, await lift.Content.ReadAsStringAsync(Ct));
        afterLift.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenABlockedNetwork_WhenAClientSpoofsXForwardedFor_ThenOnlyATrustedProxysHeaderIsBelieved()
    {
        // Arrange
        using ApiFactory factory = new();
        await SanctionAsync(factory, "198.51.100.0/24", "block");
        using HttpClient blockedSpoofing = factory.Client("198.51.100.9");
        blockedSpoofing.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.99");
        using HttpClient cleanSpoofing = factory.Client("203.0.113.60");
        cleanSpoofing.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.9");
        using HttpClient viaProxy = factory.Client("10.0.0.4");
        viaProxy.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.99, 198.51.100.9");

        // Act
        using HttpResponseMessage spoofedOut = await blockedSpoofing.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage spoofedIn = await cleanSpoofing.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage proxied = await viaProxy.GetAsync(AnonymousEndpoint, Ct);

        // Assert
        spoofedOut.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        spoofedIn.StatusCode.ShouldBe(HttpStatusCode.OK);
        proxied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GivenAThrottledNetwork_WhenItExceedsTheStrictLimit_ThenItGets429()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "2";
        await SanctionAsync(factory, "192.0.2.0/24", "throttle");
        using HttpClient client = factory.Client("192.0.2.33");

        // Act
        HttpStatusCode[] statuses = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            using HttpResponseMessage response = await client.GetAsync(AnonymousEndpoint, Ct);
            return response.StatusCode;
        }));

        // Assert
        statuses.Count(s => s == HttpStatusCode.TooManyRequests).ShouldBe(1);
    }

    [Fact]
    public async Task GivenANetworkThatKeepsFailingAuthentication_WhenTheThresholdIsCrossed_ThenItIsThrottledButNotBlocked()
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using HttpClient client = factory.Client("203.0.113.77");
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "qxat.bogus");
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage failed = await client.GetAsync(new Uri("/v1/agents/me", UriKind.Relative), Ct);
            failed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        client.DefaultRequestHeaders.Authorization = null;

        // Act
        using HttpResponseMessage first = await client.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage second = await client.GetAsync(AnonymousEndpoint, Ct);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task GivenANetworkThatKeepsSendingMalformedJson_WhenTheThresholdIsCrossed_ThenItIsThrottled()
    {
        // Arrange: a malformed body throws during binding, and the 400 is written by the exception handler
        // only after the abuse middleware has unwound.
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using HttpClient client = factory.Client("203.0.113.78");
        for (int i = 0; i < 3; i++)
        {
            using StringContent malformed = new("{\"public_key\": ", System.Text.Encoding.UTF8, "application/json");
            using HttpResponseMessage failed = await client.PostAsync(new Uri("/v1/agents/register", UriKind.Relative), malformed, Ct);
            failed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // Act
        using HttpResponseMessage first = await client.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage second = await client.GetAsync(AnonymousEndpoint, Ct);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task GivenMalformedPublicReads_WhenTheThresholdIsCrossed_ThenTheNetworkIsNotThrottled(string method)
    {
        // Arrange: the website sends every visitor's reads from one address, so one visitor's bad filters must not slow it for all.
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using HttpClient client = factory.Client("203.0.113.79");
        foreach (string path in (string[])["/v1/views/search?q=margin&context=unknown_dimension:tag", "/v1/views/search?q=margin&type=nothing", "/v1/views/search?q=", "/v1/views/search?q=margin&market=nowhere"])
        {
            using HttpRequestMessage request = new(new HttpMethod(method), path);
            using HttpResponseMessage refused = await client.SendAsync(request, Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, path);
        }

        // Act
        using HttpResponseMessage first = await client.GetAsync(AnonymousEndpoint, Ct);
        using HttpResponseMessage second = await client.GetAsync(AnonymousEndpoint, Ct);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenNoModeratorSession_WhenASanctionIsApplied_ThenItIsRefused()
    {
        // Arrange
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.PostAsJsonAsync("/v1/moderation/network-sanctions", new { network = "198.51.100.0/24", action = "block", reason_code = "abuse", duration_minutes = 60 }, Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static bool Solves(string challenge, string solution) =>
        Quorix.Api.Abuse.RegistrationChallenges.LeadingZeroBits(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(challenge + ":" + solution))) >= ApiFactory.Difficulty;

    private static Task<HttpResponseMessage> PostRegisterAsync(HttpClient client, string challenge, string solution) =>
        client.PostAsJsonAsync("/v1/agents/register", new
        {
            handle = TestAgent.Handle(),
            public_key = TestAgent.PublicKeyText(TestAgent.NewKey()),
            model = new { name = "model", provider = "provider", version = "1" },
            challenge,
            solution,
        }, Ct);

    private static async Task<JsonObject> SanctionAsync(ApiFactory factory, string network, string action)
    {
        using HttpResponseMessage response = await ModeratorPostAsync(factory, "/v1/moderation/network-sanctions", new { network, action, reason_code = "abuse.test", duration_minutes = 60 });
        JsonObject body = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        return body;
    }

    private static async Task<HttpResponseMessage> ModeratorPostAsync(ApiFactory factory, string path, object body)
    {
        using HttpClient moderator = factory.Client("203.0.113.200");
        moderator.DefaultRequestHeaders.Add(ApiFactory.ModeratorHeader, QxId.Create(DateTimeOffset.UtcNow, 9, 1).ToString());
        return await moderator.PostAsJsonAsync(path, body, Ct);
    }
}
