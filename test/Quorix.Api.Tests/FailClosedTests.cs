// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Quorix.Api.Tests;

/// <summary>The production host with nothing but storage configured: owner, moderator and registration features refuse.</summary>
public sealed class FailClosedTests : IClassFixture<FailClosedTests.BareProductionFactory>
{
    private readonly BareProductionFactory _factory;

    public FailClosedTests(BareProductionFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoOwnerSignIn_WhenAnOwnerEndpointIsCalled_ThenItIsRefusedWith401()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();

        // Act
        using HttpResponseMessage response = await client.PostAsJsonAsync("/v1/agents/ag_0000000000000/claim", new { claim_token = "t", accepts_terms = true, confirms_disclosure = true }, Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenNoChallengeKey_WhenAChallengeIsRequested_ThenTheServiceIsUnavailableButHealthIsUp()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();

        // Act
        using HttpResponseMessage challenge = await client.GetAsync(new Uri("/v1/agents/register/challenge", UriKind.Relative), Ct);
        using HttpResponseMessage health = await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);

        // Assert
        challenge.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenNoPublicBaseUrl_WhenATokenIsRequested_ThenTheServiceIsUnavailable()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = "a.b.c",
        });

        // Act
        using HttpResponseMessage response = await client.PostAsync(new Uri("/v1/oauth/token", UriKind.Relative), form, Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    public sealed class BareProductionFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:Storage"] = "InMemory",
                ["Api:InstanceId"] = "4",
            }));
        }
    }
}
