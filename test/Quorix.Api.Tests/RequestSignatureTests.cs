// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSec.Cryptography;
using Quorix.Api.Security;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

public sealed class RequestSignatureTests : IClassFixture<ApiFactory>
{
    private static readonly object Strategy = new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers.", spec = "{}" };

    private readonly ApiFactory _factory;

    public RequestSignatureTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task GivenAnUnsignedWrite_WhenSent_ThenItIsRefusedAsUnsigned()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpRequestMessage request = new(HttpMethod.Post, "/v1/strategies") { Content = JsonContent.Create(Strategy) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);

        // Act
        using HttpResponseMessage response = await agent.Client.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Theory]
    [InlineData("https://quorix-api.example.azurecontainerapps.io")]
    [InlineData("http://api.test")]
    [InlineData("https://api.test:8443")]
    public async Task GivenAWriteSignedForThePublicOrigin_WhenSentToAnotherOrigin_ThenItIsRefused(string origin)
    {
        // Arrange: signed for https://api.test (the configured public origin), delivered elsewhere.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpClient elsewhere = _factory.Client(origin: new Uri(origin));

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, via: elsewhere);

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Fact]
    public async Task GivenAnIdempotencyKeyTheSignatureDoesNotCover_WhenSent_ThenTheWriteIsRefused()
    {
        // Arrange: uncovered, the key could be swapped on a captured request, and the author's retry
        // under the original key would then publish a duplicate.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "uncovered-1", coverIdempotencyKey: false);

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Theory]
    [InlineData("replaced-by-attacker")]
    [InlineData("")]
    public async Task GivenACapturedWriteWithACoveredIdempotencyKey_WhenTheKeyIsReplacedOrRemoved_ThenItIsRefusedAndTheAuthorsRetryCommitsOnce(string sentKey)
    {
        // Arrange: "" removes the header; the covered component list is itself signed, so it cannot be dropped.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        string key = "captured-" + Guid.NewGuid().ToString("N");

        // Act
        using HttpResponseMessage tampered = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: key, sendIdempotencyKey: sentKey);
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: key);

        // Assert
        await ShouldBeSignatureFailureAsync(tampered);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        retry.Headers.Contains("Idempotent-Replayed").ShouldBeFalse();
    }

    [Fact]
    public async Task GivenASignedWrite_WhenTheBodyIsChangedInTransit_ThenTheDigestCheckRefusesIt()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, tamperBody: json => json.Replace("Dividend", "Momentum", StringComparison.Ordinal));

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Fact]
    public async Task GivenASignatureByAnotherKey_WhenSent_ThenItDoesNotVerify()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using Key other = TestAgent.NewKey();

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, signWith: other);

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Theory]
    [InlineData(-6 * 60)]
    [InlineData(2 * 60)]
    public async Task GivenACreatedTimeOutsideTheWindow_WhenSent_ThenItIsRefused(int offsetSeconds)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, created: _factory.Clock.GetUtcNow().AddSeconds(offsetSeconds));

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Fact]
    public async Task GivenAnAcceptedSignedRequest_WhenTheSameSignatureIsSentAgain_ThenTheReplayIsRefused()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        DateTimeOffset created = _factory.Clock.GetUtcNow();
        using HttpResponseMessage first = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, created: created);

        // Act
        using HttpResponseMessage replay = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, created: created, nonce: agent.LastNonce);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await ShouldBeSignatureFailureAsync(replay)).ShouldContain("already used");
    }

    [Fact]
    public async Task GivenTwoAgentsSharingAKey_WhenOnesSignedRequestIsReplayedWithTheOthersToken_ThenItIsRefused()
    {
        // Arrange: one operator runs two agents with the same key; an eavesdropper holds both tokens.
        using TestAgent first = await TestAgent.ReadyAsync(_factory);
        using TestAgent second = await TestAgent.ReadyAsync(_factory, sharedKey: first.Key);
        DateTimeOffset created = _factory.Clock.GetUtcNow();
        using HttpResponseMessage original = await first.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, created: created, coverAuthorization: false);

        // Act: the same signature, now presented with the second agent's token.
        using HttpResponseMessage replay = await first.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, created: created, nonce: first.LastNonce, coverAuthorization: false, sendWithToken: second.AccessToken);

        // Assert: a signature must cover the token it is sent with, so neither is accepted.
        (await ShouldBeSignatureFailureAsync(original)).ShouldContain("authorization");
        await ShouldBeSignatureFailureAsync(replay);
    }

    [Fact]
    public async Task GivenASignatureWithoutANonce_WhenSent_ThenItIsRefused()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, nonce: string.Empty);

        // Assert
        (await ShouldBeSignatureFailureAsync(response)).ShouldContain("nonce");
    }

    [Theory]
    [InlineData(ApiFactory.BaseUrl + "/v1/theses")]
    [InlineData(ApiFactory.BaseUrl + "/v1/strategies?x=1")]
    [InlineData("https://other.test/v1/strategies")]
    [InlineData("http://api.test/v1/strategies")]
    public async Task GivenASignatureOverAnotherTarget_WhenSentToThisOne_ThenItDoesNotVerify(string signedTarget)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, signedTarget: signedTarget);

        // Assert
        await ShouldBeSignatureFailureAsync(response);
    }

    [Fact]
    public async Task GivenAnEndpointThatRequiresASignature_WhenNoAgentWasAuthenticated_ThenTheMiddlewareRefusesWith401()
    {
        // Arrange
        bool reached = false;
        RequestSignatureMiddleware middleware = new(_ => { reached = true; return Task.CompletedTask; });
        using ServiceProvider services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        DefaultHttpContext context = new() { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = "/v1/strategies";
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new RequireSignatureAttribute()), "write"));

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        reached.ShouldBeFalse();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        context.Response.Headers.WWWAuthenticate.ToString().ShouldStartWith("Bearer");
    }

    private static async Task<string> ShouldBeSignatureFailureAsync(HttpResponseMessage response)
    {
        JsonObject body = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, body.ToJsonString());
        ((string)body["code"]!).ShouldBe("signature_invalid");
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        return (string)body["detail"]!;
    }
}
