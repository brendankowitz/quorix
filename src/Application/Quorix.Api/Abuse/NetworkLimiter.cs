// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;

namespace Quorix.Api.Abuse;

/// <summary>
/// The limits that run before authentication, so that nothing a client sends (a flood of forged bearer
/// tokens included) reaches storage beyond them: the replica's concurrency cap, then one fixed window per
/// client network. A network's requests share a window by class: without credentials, with a bearer token
/// (a larger budget, because many honest agents can share one egress), or throttled (a moderator throttle
/// for everyone, the automatic throttle for unauthenticated requests). Per agent limits run after
/// authentication in <see cref="RateLimiting"/>.
/// </summary>
public sealed class NetworkLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<NetworkLimiter.Request> _limiter;

    public NetworkLimiter(IOptions<AbuseOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        RateLimitOptions limits = options.Value.RateLimits;
        _limiter = PartitionedRateLimiter.CreateChained(
            PartitionedRateLimiter.Create<Request, string>(_ => RateLimitPartition.GetConcurrencyLimiter(
                "global", _ => new ConcurrencyLimiterOptions { PermitLimit = limits.GlobalConcurrency, QueueLimit = 0 })),
            PartitionedRateLimiter.Create<Request, string>(request => request.Class switch
            {
                NetworkClass.Throttled => Window("throttled:" + request.Network, limits.ThrottledPerMinute),
                NetworkClass.Credentialed => Window("bearer:" + request.Network, limits.CredentialedNetworkPerMinute),
                _ => Window("anonymous:" + request.Network, limits.AnonymousPerMinute),
            }));
    }

    /// <summary>How a request is counted against its network.</summary>
    public enum NetworkClass
    {
        Anonymous,
        Credentialed,
        Throttled,
    }

    /// <summary>Takes a permit; the lease holds a concurrency slot until disposed.</summary>
    public RateLimitLease Acquire(string network, NetworkClass networkClass) =>
        _limiter.AttemptAcquire(new Request(network, networkClass));

    public void Dispose() => _limiter.Dispose();

    private static RateLimitPartition<string> Window(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true });

    public readonly record struct Request(string Network, NetworkClass Class);
}
