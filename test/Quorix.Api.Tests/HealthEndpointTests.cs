// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Json;
using Medino;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Quorix.Api.Tests;

public sealed class HealthEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task GivenTheApi_WhenHealthIsRequested_ThenItReturnsOkWithTheServiceName()
    {
        // Arrange
        using HttpClient client = factory.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        HealthResponse? body = await response.Content.ReadFromJsonAsync<HealthResponse>(TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldNotBeNull();
        body.Service.ShouldBe(HealthResponse.ServiceName);
        body.Status.ShouldBe("ok");
    }

    [Fact]
    public async Task GivenTheApi_WhenLivenessIsRequested_ThenItReturnsOk()
    {
        // Arrange
        using HttpClient client = factory.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync(new Uri("/alive", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public void GivenTheApiHost_WhenARequestScopeResolvesTheMediator_ThenAutofacSuppliesIt()
    {
        // Arrange
        using IServiceScope scope = factory.Services.CreateScope();

        // Act
        IMediator? mediator = scope.ServiceProvider.GetService<IMediator>();

        // Assert
        mediator.ShouldNotBeNull();
    }
}
