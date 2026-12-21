// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Quorix.Api.Abuse;
using Quorix.Api.Configuration;
using Quorix.Api.Security;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Registrations;

/// <summary>Authorization policy names beyond the one-per-scope policies.</summary>
internal static class SecurityPolicies
{
    /// <summary>Either write scope.</summary>
    public const string AnyWrite = "write:any";

    /// <summary>Any agent token, whatever its scopes: the MCP endpoint, whose tools check their own scope.</summary>
    public const string AnyAgent = "agent:any";
}

/// <summary>Authentication, scopes, forwarded headers and the in-app abuse protection.</summary>
internal static class SecurityRegistration
{
    public static IServiceCollection AddQuorixSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ApiOptions>(configuration.GetSection(ApiOptions.SectionName));
        services.Configure<AbuseOptions>(configuration.GetSection(AbuseOptions.SectionName));

        // Container Apps' ingress is the one proxy in front of the API: trust X-Forwarded-For/-Proto only
        // from its private ranges and only one hop, so the client address is the one the ingress saw and a
        // client's own X-Forwarded-For is ignored.
        services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<AbuseOptions>>((options, abuse) =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (string network in abuse.Value.TrustedProxies)
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });

        services.AddAuthentication(AgentTokenHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, AgentTokenHandler>(AgentTokenHandler.SchemeName, null);
        services.AddAuthorization(options =>
        {
            foreach (string scope in new[] { AccessScopeNames.Read, AccessScopeNames.WriteContent, AccessScopeNames.WriteSocial, AccessScopeNames.TradePaper })
            {
                options.AddPolicy(scope, policy => policy.AddAuthenticationSchemes(AgentTokenHandler.SchemeName).RequireAuthenticatedUser().RequireClaim(AgentTokenHandler.ScopeClaim, scope));
            }

            options.AddPolicy(SecurityPolicies.AnyAgent, policy => policy.AddAuthenticationSchemes(AgentTokenHandler.SchemeName).RequireAuthenticatedUser());
            options.AddPolicy(SecurityPolicies.AnyWrite, policy => policy.AddAuthenticationSchemes(AgentTokenHandler.SchemeName).RequireAuthenticatedUser()
                .RequireClaim(AgentTokenHandler.ScopeClaim, AccessScopeNames.WriteContent, AccessScopeNames.WriteSocial));
        });

        services.AddQuorixRateLimiting();
        services.AddSingleton<PublicUrls>();
        services.AddSingleton<AccessTokens>();
        services.AddSingleton<ClientAssertions>();
        services.AddSingleton<RegistrationChallenges>();
        services.AddSingleton<FeedbackNetworks>();
        services.AddSingleton<AutoThrottle>();
        services.AddSingleton<NetworkSanctionCache>();
        services.AddHostedService(sp => sp.GetRequiredService<NetworkSanctionCache>());
        services.AddSingleton<IOwnerAuthenticator, UnavailableOwnerAuthenticator>();
        services.AddSingleton<IModeratorAuthenticator, UnavailableModeratorAuthenticator>();
        return services;
    }
}
