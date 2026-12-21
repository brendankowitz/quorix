// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Quorix.Api.Security;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>POST /v1/oauth/revoke (RFC 7009): an agent releases one of its own tokens.</summary>
public sealed class TokenRevocationTests : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ApiFactory _factory;

    public TokenRevocationTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task GivenAnAgentAtItsTokenLimit_WhenItRevokesOneToken_ThenThatTokenStopsWorkingAndANewOneCanBeIssued()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        List<string> held = [];
        for (int i = 0; i < AccessTokens.MaxActivePerAgent; i++)
        {
            held.Add(await agent.TokenAsync());
        }

        using HttpResponseMessage full = await agent.RequestTokenAsync();

        // Act
        using HttpResponseMessage revoked = await RevokeAsync(agent, held[0]);
        using HttpResponseMessage gone = await MeAsync(agent, held[0]);
        using HttpResponseMessage kept = await MeAsync(agent, held[1]);
        using HttpResponseMessage reissued = await agent.RequestTokenAsync();
        using HttpResponseMessage again = await RevokeAsync(agent, held[0]);

        // Assert
        full.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync(Ct));
        revoked.Headers.CacheControl!.NoStore.ShouldBeTrue();
        gone.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        kept.StatusCode.ShouldBe(HttpStatusCode.OK);
        reissued.StatusCode.ShouldBe(HttpStatusCode.OK, await reissued.Content.ReadAsStringAsync(Ct));
        again.StatusCode.ShouldBe(HttpStatusCode.OK, "a token already revoked is answered as RFC 7009 requires");
    }

    [Fact]
    public async Task GivenAnotherAgentsToken_WhenRevoked_ThenTheAnswerIsTheSameAndTheTokenStillWorks()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using TestAgent other = await TestAgent.RegisterAsync(_factory);
        string othersToken = await other.TokenAsync();

        // Act
        using HttpResponseMessage foreign = await RevokeAsync(agent, othersToken);
        using HttpResponseMessage garbage = await RevokeAsync(agent, "not-a-token");
        using HttpResponseMessage stillWorks = await MeAsync(other, othersToken);

        // Assert
        foreign.StatusCode.ShouldBe(HttpStatusCode.OK);
        garbage.StatusCode.ShouldBe(HttpStatusCode.OK);
        stillWorks.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenNoValidClientAuthentication_WhenRevoking_ThenNothingIsRevoked()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using TestAgent other = await TestAgent.RegisterAsync(_factory);
        string token = await agent.TokenAsync();
        string used = agent.Assertion();
        using (HttpResponseMessage first = await RevokeAsync(agent, "not-a-token", used))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Act
        using HttpResponseMessage replayed = await RevokeAsync(agent, token, used);
        using HttpResponseMessage wrongKey = await RevokeAsync(agent, token, other.Assertion(issuer: agent.AgentId));
        using HttpResponseMessage noAssertion = await RevokeAsync(agent, token, assertion: string.Empty);
        using HttpResponseMessage noToken = await RevokeAsync(agent, token: null);
        using HttpResponseMessage stillWorks = await MeAsync(agent, token);

        // Assert
        replayed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        wrongKey.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        noAssertion.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)(await TestAgent.Json(noAssertion))["error"]!).ShouldBe("invalid_client");
        noToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)(await TestAgent.Json(noToken))["error"]!).ShouldBe("invalid_request");
        stillWorks.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenAClientIdThatIsNotTheAssertionsIssuer_WhenRevoking_ThenItIsRefusedAndTheTokenStillWorks()
    {
        // Arrange
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using TestAgent other = await TestAgent.RegisterAsync(_factory);
        string token = await agent.TokenAsync();

        // Act
        using HttpResponseMessage mismatched = await RevokeAsync(agent, token, clientId: other.AgentId);
        using HttpResponseMessage stillWorks = await MeAsync(agent, token);
        using HttpResponseMessage matching = await RevokeAsync(agent, token, clientId: agent.AgentId);
        using HttpResponseMessage gone = await MeAsync(agent, token);

        // Assert
        mismatched.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        ((string)(await TestAgent.Json(mismatched))["error"]!).ShouldBe("invalid_client");
        stillWorks.StatusCode.ShouldBe(HttpStatusCode.OK);
        matching.StatusCode.ShouldBe(HttpStatusCode.OK, await matching.Content.ReadAsStringAsync(Ct));
        gone.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenTheAuthorizationServerMetadata_WhenRead_ThenItNamesTheRevocationEndpoint()
    {
        // Act
        JsonObject metadata = (await _factory.Client().GetFromJsonAsync<JsonObject>("/.well-known/oauth-authorization-server", Ct))!;

        // Assert
        ((string)metadata["revocation_endpoint"]!).ShouldBe(ApiFactory.BaseUrl + PublicUrls.RevocationPath);
        metadata["revocation_endpoint_auth_methods_supported"]!.AsArray().Select(m => (string)m!).ShouldBe(["private_key_jwt"]);
    }

    private static async Task<HttpResponseMessage> RevokeAsync(TestAgent agent, string? token, string? assertion = null, string? clientId = null)
    {
        Dictionary<string, string> form = new()
        {
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = assertion ?? agent.Assertion(),
        };
        if (token is not null)
        {
            form["token"] = token;
            form["token_type_hint"] = "access_token";
        }

        if (clientId is not null)
        {
            form["client_id"] = clientId;
        }

        using FormUrlEncodedContent content = new(form);
        return await agent.Client.PostAsync(new Uri(PublicUrls.RevocationPath, UriKind.Relative), content, Ct);
    }

    private static async Task<HttpResponseMessage> MeAsync(TestAgent agent, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/agents/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await agent.Client.SendAsync(request, Ct);
    }
}
