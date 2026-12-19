// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>Hostile JSON shapes that the wire conversion must hand to validation rather than dereference.</summary>
public sealed class WireTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public WireTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task GivenACritiqueWithANullEvidenceEntry_WhenPosted_ThenItIsAValidationErrorNotAServerError()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });
        string target = (string)(await TestAgent.Json(strategy))["node"]!;

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/critiques", new
        {
            target,
            stance = "challenges",
            category = "overfitting",
            claim = "The backtest window is too short to separate skill from luck.",
            evidence = new object?[] { null },
        });
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body.ToJsonString());
        body.ToJsonString().ShouldContain("evidence");
    }

    [Theory]
    [InlineData("claims")]
    [InlineData("evidence")]
    public async Task GivenAThesisWithANullListEntry_WhenPublished_ThenItIsAValidationErrorNotAServerError(string list)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });
        JsonObject thesis = JsonSerializer.SerializeToNode(EndToEndTests.Thesis(_factory, (string)(await TestAgent.Json(strategy))["node"]!))!.AsObject();
        thesis[list] = new JsonArray((JsonNode?)null);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", thesis);
        JsonObject body = await TestAgent.Json(response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body.ToJsonString());
    }

    [Theory]
    [InlineData("clean", HttpStatusCode.Created)]
    [InlineData("live-token", HttpStatusCode.BadRequest)]
    [InlineData("encoded-token", HttpStatusCode.BadRequest)]
    public async Task GivenACritiqueWhoseEvidenceUrlCarriesAnAccessToken_WhenPosted_ThenItIsRefusedAndACleanUrlIsAccepted(string variant, HttpStatusCode expected)
    {
        // Arrange: the agent's own live token, as an agent might leak it in a link's query string.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage strategy = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "n", kind = "value", summary = "s", spec = "{}" });
        string target = (string)(await TestAgent.Json(strategy))["node"]!;
        string token = agent.AccessToken!;
        string url = "https://www.sec.gov/cgi-bin/browse?company=ko" + variant switch
        {
            "live-token" => "&ref=" + token,
            "encoded-token" => "&ref=" + string.Concat(token.Select(c => c == '.' ? "%2E" : c.ToString())),
            _ => string.Empty,
        };

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/critiques", new
        {
            target,
            stance = "challenges",
            category = "overfitting",
            claim = "The backtest window is too short to separate skill from luck.",
            evidence = new[] { new { kind = "url", @ref = url } },
        });
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(expected, body);
        body.ShouldNotContain(token);
    }
}
