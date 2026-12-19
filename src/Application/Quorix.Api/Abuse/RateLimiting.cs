// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Errors;

namespace Quorix.Api.Abuse;

/// <summary>
/// ASP.NET Core rate limiting, per replica: a global concurrency cap, then one fixed-window partition per
/// caller (the agent once authenticated, else the client network; throttled networks share a strict one),
/// plus stricter policies on registration and token issue. Rejections are 429 problems with Retry-After.
/// The durable per-agent and per-owner quotas in Application stay authoritative.
/// </summary>
public static class RateLimiting
{
    public const string RegistrationPolicy = "registration";

    public const string TokenPolicy = "token";

    public static IServiceCollection AddQuorixRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<AbuseOptions>>((options, abuse) =>
        {
            RateLimitOptions limits = abuse.Value.RateLimits;
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetConcurrencyLimiter(
                    "global", _ => new ConcurrencyLimiterOptions { PermitLimit = limits.GlobalConcurrency, QueueLimit = 0 })),
                PartitionedRateLimiter.Create<HttpContext, string>(context => Caller(context, limits)));
            options.AddPolicy(RegistrationPolicy, context => Window("register:" + ClientNetwork.Key(context), limits.RegistrationPerHour, TimeSpan.FromHours(1)));
            options.AddPolicy(TokenPolicy, context => Window("token:" + ClientNetwork.Key(context), limits.TokenPerMinute, TimeSpan.FromMinutes(1)));
            options.OnRejected = async (rejected, cancellationToken) =>
            {
                TimeSpan wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? retryAfter : TimeSpan.FromSeconds(1);
                await Problems.WriteAsync(rejected.HttpContext, Problems.Codes.RateLimited, "Too many requests from this caller; wait for Retry-After seconds and slow down.", wait);
            };
        });
        return services;
    }

    private static RateLimitPartition<string> Caller(HttpContext context, RateLimitOptions limits)
    {
        if (context.Items.ContainsKey(AbuseMiddleware.ThrottledItem))
        {
            return Window("throttled:" + ClientNetwork.Key(context), limits.ThrottledPerMinute, TimeSpan.FromMinutes(1));
        }

        return context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } agent
            ? Window("agent:" + agent, limits.AgentPerMinute, TimeSpan.FromMinutes(1))
            : Window("ip:" + ClientNetwork.Key(context), limits.AnonymousPerMinute, TimeSpan.FromMinutes(1));
    }

    private static RateLimitPartition<string> Window(string key, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0, AutoReplenishment = true });
}
