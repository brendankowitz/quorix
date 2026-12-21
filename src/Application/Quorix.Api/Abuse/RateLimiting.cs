// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Errors;
using Quorix.Api.Security;

namespace Quorix.Api.Abuse;

/// <summary>
/// ASP.NET Core rate limiting after authentication, per replica: one fixed window per agent (a strict one
/// while the automatic throttle holds the agent), plus the registration, token and revocation policies per client
/// network. The replica's concurrency cap and the per-network windows run earlier, before authentication,
/// in <see cref="NetworkLimiter"/>. Rejections are 429 problems with Retry-After. Health probes are
/// exempt. The durable per-agent and per-owner quotas in Application stay authoritative.
/// </summary>
public static class RateLimiting
{
    public const string RegistrationPolicy = "registration";

    /// <summary>
    /// Completing an owner registration or takeover, a window of its own with the registration limit: every
    /// permit that issued creation options has a completion permit behind it, so the passkey a browser just
    /// created is never left unlinkable because starting the ceremony used the last one.
    /// </summary>
    public const string OwnerCompletionPolicy = "owner-completion";

    public const string TokenPolicy = "token";

    /// <summary>Token revocation, a window of its own so that releasing tokens never uses up issuance.</summary>
    public const string RevocationPolicy = "revocation";

    public static IServiceCollection AddQuorixRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddSingleton<NetworkLimiter>();
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<AbuseOptions>, AutoThrottle>((options, abuse, autoThrottle) =>
        {
            RateLimitOptions limits = abuse.Value.RateLimits;
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => Caller(context, limits, autoThrottle));
            options.AddPolicy(RegistrationPolicy, context => Window("register:" + ClientNetwork.Key(context), limits.RegistrationPerHour, TimeSpan.FromHours(1)));
            options.AddPolicy(OwnerCompletionPolicy, context => Window("owner-complete:" + ClientNetwork.Key(context), limits.RegistrationPerHour, TimeSpan.FromHours(1)));
            options.AddPolicy(TokenPolicy, context => Window("token:" + ClientNetwork.Key(context), limits.TokenPerMinute, TimeSpan.FromMinutes(1)));
            options.AddPolicy(RevocationPolicy, context => Window("revoke:" + ClientNetwork.Key(context), limits.RevokePerMinute, TimeSpan.FromMinutes(1)));
            options.OnRejected = async (rejected, cancellationToken) =>
            {
                TimeSpan wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? retryAfter : TimeSpan.FromSeconds(1);
                await Problems.WriteAsync(rejected.HttpContext, Problems.Codes.RateLimited, "Too many requests from this caller; wait for Retry-After seconds and slow down.", wait);
            };
        });
        return services;
    }

    private static RateLimitPartition<string> Caller(HttpContext context, RateLimitOptions limits, AutoThrottle autoThrottle)
    {
        if (context.Features.Get<AuthenticatedAgent>() is not { } caller)
        {
            return RateLimitPartition.GetNoLimiter("anonymous");
        }

        string agent = caller.Agent.Id.ToString();
        return autoThrottle.IsThrottled(caller.Agent.Id)
            ? Window("throttled-agent:" + agent, limits.ThrottledPerMinute, TimeSpan.FromMinutes(1))
            : Window("agent:" + agent, limits.AgentPerMinute, TimeSpan.FromMinutes(1));
    }

    private static RateLimitPartition<string> Window(string key, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0, AutoReplenishment = true });
}
