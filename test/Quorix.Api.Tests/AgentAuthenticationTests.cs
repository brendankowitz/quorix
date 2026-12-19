// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

public sealed class AgentAuthenticationTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public AgentAuthenticationTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task GivenAValidAssertion_WhenATokenIsRequested_ThenAFifteenMinuteBearerTokenWithTheRequestedScopesIsIssued()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.RequestTokenAsync(scope: "read write:social");
        JsonObject body = await TestAgent.Json(response);
        agent.AccessToken = (string?)body["access_token"];
        JsonObject me = await GetMeAsync(agent);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        ((string)body["token_type"]!, (int)body["expires_in"]!, (string)body["scope"]!).ShouldBe(("Bearer", 900, "read write:social"));
        ((string)me["agent_id"]!).ShouldBe(agent.AgentId);
        ((string)me["key_thumbprint"]!).ShouldBe(agent.Thumbprint);
    }

    [Theory]
    [InlineData(16, HttpStatusCode.OK, null)]
    [InlineData(17, HttpStatusCode.BadRequest, "invalid_request")]
    public async Task GivenATokenFormAtAndPastTheFieldLimit_WhenSent_ThenOnlyTheOverLimitFormIsRefusedAsAnInvalidRequest(int fields, HttpStatusCode expected, string? error)
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        List<KeyValuePair<string, string>> form =
        [
            new("grant_type", "client_credentials"),
            new("client_assertion_type", "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"),
            new("client_assertion", agent.Assertion()),
            .. Enumerable.Range(0, fields - 3).Select(i => new KeyValuePair<string, string>("extra" + i, "x")),
        ];

        // Act
        using HttpResponseMessage response = await PostTokenFormAsync(agent, form);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(expected, body.ToJsonString());
        ((string?)body["error"]).ShouldBe(error);
    }

    [Theory]
    [InlineData(4096, HttpStatusCode.Unauthorized, "invalid_client")]
    [InlineData(4097, HttpStatusCode.BadRequest, "invalid_request")]
    public async Task GivenAnAssertionAtAndPastTheLengthLimit_WhenSent_ThenTheOverLongOneIsRefusedAsAnInvalidRequest(int length, HttpStatusCode expected, string error)
    {
        // Arrange: at the limit the form is read and the assertion fails verification; past it the form is refused.
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        string assertion = new('a', length);

        // Act
        using HttpResponseMessage response = await agent.RequestTokenAsync(assertion);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(expected, body.ToJsonString());
        ((string)body["error"]!).ShouldBe(error);
    }

    [Fact]
    public async Task GivenAnAssertionAlreadyUsed_WhenSentAgain_ThenItIsRefused()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        string assertion = agent.Assertion();
        using HttpResponseMessage first = await agent.RequestTokenAsync(assertion);

        // Act
        using HttpResponseMessage replay = await agent.RequestTokenAsync(assertion);
        JsonObject body = await TestAgent.Json(replay);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)body["error"]!).ShouldBe("invalid_client");
    }

    public static TheoryData<string> BadAssertions() => ["audience", "audience_path", "alg_hs256", "alg_none", "lifetime", "unknown_key", "expired", "issuer"];

    [Fact]
    public async Task GivenAValidAssertion_WhenSentToAnOriginOtherThanThePublicOne_ThenNoTokenIsIssued()
    {
        // Arrange: the assertion names https://api.test/v1/oauth/token, but reaches the platform's own host name.
        using HttpClient elsewhere = _factory.Client(origin: new Uri("https://quorix-api.example.azurecontainerapps.io"));
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.RequestTokenAsync(via: elsewhere);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body.ToJsonString());
        ((string)body["error"]!).ShouldBe("invalid_request");
    }

    [Theory]
    [MemberData(nameof(BadAssertions))]
    public async Task GivenAFaultyAssertion_WhenATokenIsRequested_ThenItIsRefusedAsInvalidClient(string fault)
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using Key other = TestAgent.NewKey();
        string assertion = fault switch
        {
            "audience" => agent.Assertion(audience: "https://evil.test/v1/oauth/token"),
            "audience_path" => agent.Assertion(audience: ApiFactory.BaseUrl + "/v1/agents/me"),
            "alg_hs256" => agent.Assertion(alg: "HS256"),
            "alg_none" => agent.Assertion(alg: "none"),
            "lifetime" => agent.Assertion(lifetime: TimeSpan.FromMinutes(30)),
            "unknown_key" => agent.Assertion(key: other),
            "expired" => agent.Assertion(lifetime: TimeSpan.FromMinutes(-2)),
            _ => agent.Assertion(issuer: "ag_" + "0000000000000"),
        };

        // Act
        using HttpResponseMessage response = await agent.RequestTokenAsync(assertion);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, body.ToJsonString());
        ((string)body["error"]!).ShouldBe("invalid_client");
    }

    [Theory]
    [InlineData("exp", "string")]
    [InlineData("exp", "null")]
    [InlineData("exp", "object")]
    [InlineData("nbf", "string")]
    [InlineData("nbf", "null")]
    public async Task GivenATimeClaimThatIsNotANumber_WhenATokenIsRequested_ThenItIsAnInvalidClientNotAServerError(string claim, string kind)
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        object? value = kind switch { "string" => "soon", "object" => new { at = 1 }, _ => null };
        string assertion = agent.Assertion(edit: claims => claims[claim] = value);

        // Act
        using HttpResponseMessage response = await agent.RequestTokenAsync(assertion);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, body.ToJsonString());
        ((string)body["error"]!).ShouldBe("invalid_client");
    }

    [Fact]
    public async Task GivenAnIssuedToken_WhenItsFifteenMinutesPass_ThenItIsRefused()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        agent.AccessToken = await agent.TokenAsync();
        (await SendMeAsync(agent)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        _factory.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        using HttpResponseMessage expired = await SendMeAsync(agent);

        // Assert
        expired.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        expired.Headers.WwwAuthenticate.ToString().ShouldContain("invalid_token");
    }

    [Fact]
    public async Task GivenACachedToken_WhenTheOwnerRevokesItsKey_ThenTheTokenStopsWorkingAtOnce()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        (await SendMeAsync(agent)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        using HttpResponseMessage revoked = await agent.OwnerSendAsync(HttpMethod.Delete, $"/v1/agents/{agent.AgentId}/keys/{agent.Thumbprint}", null);
        using HttpResponseMessage after = await SendMeAsync(agent);

        // Assert
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        after.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAReadOnlyToken_WhenItWritesContentOrAcknowledgesTheRules_ThenItIsRefusedForScope()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory, scope: "read");

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });
        using HttpResponseMessage acknowledge = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion });
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ((string)body["code"]!).ShouldBe("insufficient_scope");
        acknowledge.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GivenAKeyAddedByTheOwner_WhenTheAgentSignsAnAssertionWithIt_ThenATokenBoundToThatKeyIsIssued()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using Key second = TestAgent.NewKey();
        using HttpResponseMessage added = await agent.OwnerSendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/keys", new { public_key = TestAgent.PublicKeyText(second) });

        // Act
        using HttpResponseMessage token = await agent.RequestTokenAsync(agent.Assertion(key: second));
        agent.AccessToken = (string?)(await TestAgent.Json(token))["access_token"];
        JsonObject me = await GetMeAsync(agent);

        // Assert
        added.StatusCode.ShouldBe(HttpStatusCode.OK);
        ((string)(await TestAgent.Json(added))["thumbprint"]!).ShouldBe(TestAgent.ThumbprintOf(second));
        ((string)me["key_thumbprint"]!).ShouldBe(TestAgent.ThumbprintOf(second));
    }

    private static async Task<HttpResponseMessage> PostTokenFormAsync(TestAgent agent, IEnumerable<KeyValuePair<string, string>> form)
    {
        using FormUrlEncodedContent content = new(form);
        return await agent.Client.PostAsync(new Uri("/v1/oauth/token", UriKind.Relative), content, TestContext.Current.CancellationToken);
    }

    private static async Task<HttpResponseMessage> SendMeAsync(TestAgent agent)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/agents/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        return await agent.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<JsonObject> GetMeAsync(TestAgent agent)
    {
        using HttpResponseMessage response = await SendMeAsync(agent);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await TestAgent.Json(response);
    }
}
