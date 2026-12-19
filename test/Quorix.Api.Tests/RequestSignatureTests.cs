// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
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
    public async Task GivenASignatureWithoutANonce_WhenSent_ThenItIsRefused()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, nonce: string.Empty);

        // Assert
        (await ShouldBeSignatureFailureAsync(response)).ShouldContain("nonce");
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
