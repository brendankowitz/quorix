// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using Quorix.Api.Configuration;
using Quorix.Api.Security;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>Issuance and revocation under the default per-network limits.</summary>
public sealed class TokenRevocationRateLimitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTheDefaultLimits_WhenAClientStartsAndExitsRepeatedly_ThenRevocationsNeverDelayATokenAndAreThemselvesBounded()
    {
        // Arrange: issuance and revocation at their defaults; registration stays unlimited for setup.
        using ApiFactory factory = new();
        factory.Settings.Remove("Abuse:RateLimits:TokenPerMinute");
        factory.Settings.Remove("Abuse:RateLimits:RevokePerMinute");
        RateLimitOptions defaults = new();
        using TestAgent agent = await TestAgent.RegisterAsync(factory);

        // Act: one token and one revocation per run, as the bridge does, for a whole issuance window.
        List<HttpStatusCode> issued = [], revoked = [];
        for (int run = 0; run < defaults.TokenPerMinute; run++)
        {
            using HttpResponseMessage token = await agent.RequestTokenAsync();
            issued.Add(token.StatusCode);
            string? value = token.IsSuccessStatusCode ? (string?)(await TestAgent.Json(token))["access_token"] : "none";
            using HttpResponseMessage revocation = await RevokeAsync(agent, value!);
            revoked.Add(revocation.StatusCode);
        }

        // Then the revocation window on its own, up to and past its limit.
        List<HttpStatusCode> more = [];
        for (int i = defaults.TokenPerMinute; i <= defaults.RevokePerMinute; i++)
        {
            using HttpResponseMessage revocation = await RevokeAsync(agent, "not-a-token");
            more.Add(revocation.StatusCode);
        }

        // Assert
        issued.ShouldAllBe(status => status == HttpStatusCode.OK, "every run gets its token");
        revoked.ShouldAllBe(status => status == HttpStatusCode.OK, "normal use never hits the revocation limit");
        more.Take(more.Count - 1).ShouldAllBe(status => status == HttpStatusCode.OK);
        more[^1].ShouldBe(HttpStatusCode.TooManyRequests, "revocation has a limit of its own");
    }

    private static async Task<HttpResponseMessage> RevokeAsync(TestAgent agent, string token)
    {
        using FormUrlEncodedContent content = new(new Dictionary<string, string>
        {
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = agent.Assertion(),
            ["token"] = token,
        });
        return await agent.Client.PostAsync(new Uri(PublicUrls.RevocationPath, UriKind.Relative), content, Ct);
    }
}
