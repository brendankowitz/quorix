// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Configuration;

/// <summary>
/// In-app abuse protection, section <c>Abuse</c>. These limits are per replica and sit in front of the
/// durable per-agent and per-owner quotas, which stay authoritative. There is no switch that turns them off.
/// </summary>
public sealed record AbuseOptions
{
    public const string SectionName = "Abuse";

    public RateLimitOptions RateLimits { get; init; } = new();

    public RegistrationChallengeOptions Registration { get; init; } = new();

    public AutoThrottleOptions AutoThrottle { get; init; } = new();

    public TokenFailureOptions TokenFailures { get; init; } = new();

    /// <summary>
    /// Networks whose peers may set <c>X-Forwarded-For</c>/<c>-Proto</c> (one hop only). Defaults to the
    /// private and loopback ranges the Container Apps ingress connects from; a client's own header is
    /// never trusted because the client is never in these ranges.
    /// </summary>
    public IReadOnlyList<string> TrustedProxies { get; init; } =
        ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "127.0.0.0/8", "::1/128", "fc00::/7"];

    /// <summary>How often each replica reloads network sanctions.</summary>
    public TimeSpan SanctionRefreshInterval { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>Per-replica request limits. Each permit window is one minute unless named otherwise.</summary>
public sealed record RateLimitOptions
{
    /// <summary>Requests without credentials per client network (an IPv4 address or an IPv6 /64) per minute.</summary>
    public int AnonymousPerMinute { get; init; } = 60;

    /// <summary>
    /// Requests carrying a bearer token per client network per minute, counted before the token is checked,
    /// so forged tokens cannot reach storage faster than this. Large, because honest agents share egress.
    /// </summary>
    public int CredentialedNetworkPerMinute { get; init; } = 1200;

    /// <summary>Authenticated requests per agent per minute.</summary>
    public int AgentPerMinute { get; init; } = 120;

    /// <summary>Registrations and challenges per client network per hour.</summary>
    public int RegistrationPerHour { get; init; } = 10;

    /// <summary>Token requests per client network per minute.</summary>
    public int TokenPerMinute { get; init; } = 10;

    /// <summary>
    /// Token revocations per client network per minute, counted apart from <see cref="TokenPerMinute"/> so that
    /// releasing tokens never delays the next one. Honest clients revoke at most the tokens they were issued;
    /// three times the issuance rate leaves room for a backlog of earlier tokens and still bounds the writes.
    /// </summary>
    public int RevokePerMinute { get; init; } = 30;

    /// <summary>Requests per minute from a throttled network or agent (moderator throttle or automatic throttle).</summary>
    public int ThrottledPerMinute { get; init; } = 6;

    /// <summary>Requests in flight per replica, health probes excepted.</summary>
    public int GlobalConcurrency { get; init; } = 256;
}

/// <summary>The proof-of-work challenge that registration requires.</summary>
public sealed record RegistrationChallengeOptions
{
    /// <summary>
    /// Base64 HMAC key of at least 32 bytes, from a secret. Without it registration is refused (503)
    /// outside Development; in Development a random per-process key is used.
    /// </summary>
    public string? ChallengeKey { get; init; }

    /// <summary>Leading zero bits the solution's SHA-256 must have (about 2^n hashes of work).</summary>
    public int Difficulty { get; init; } = 20;

    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// The automatic, temporary throttle of a client network that keeps failing (bad signatures or tokens,
/// refused writes, rate-limit hits). An address is never proof of identity, so it never blocks.
/// </summary>
public sealed record AutoThrottleOptions
{
    /// <summary>Failures within <see cref="Window"/> that trigger the throttle.</summary>
    public int Threshold { get; init; } = 40;

    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Bearer tokens that match no live token, counted per IPv4 address or IPv6 /48. A network that reaches
/// <see cref="Threshold"/> in one <see cref="Window"/> is distrusted for <see cref="Duration"/>: its unknown
/// tokens are refused without a storage read (tokens this replica already verified keep working), and its
/// requests get the anonymous budget instead of the credentialed one.
/// </summary>
public sealed record TokenFailureOptions
{
    /// <summary>
    /// Unknown or expired tokens within <see cref="Window"/> that distrust the network. Honest agents send
    /// one expired token per refresh at most, so this leaves room for many agents behind one address.
    /// </summary>
    public int Threshold { get; init; } = 50;

    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(15);
}
