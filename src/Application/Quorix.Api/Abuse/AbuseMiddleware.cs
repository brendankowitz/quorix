// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Threading.RateLimiting;
using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Domain.Network;
using Quorix.ServiceDefaults;

namespace Quorix.Api.Abuse;

/// <summary>
/// Runs before authentication and before any storage access. Health probes pass untouched, so an overload
/// or a sanction never makes the platform restart a healthy replica. Otherwise: refuses blocked networks
/// (403); takes a permit from <see cref="NetworkLimiter"/> (429 when there is none), throttling the
/// network's class when a moderator throttle is in force, or, for requests without credentials, when the
/// automatic throttle is, and giving requests with credentials the larger budget only while the network's
/// tokens are trusted (<see cref="AutoThrottle.AreTokensDistrusted"/>); and after the request counts a failure response against the agent when one was
/// authenticated, or against the network otherwise.
/// </summary>
public sealed class AbuseMiddleware(RequestDelegate next, NetworkSanctionCache sanctions, AutoThrottle autoThrottle, NetworkLimiter limiter)
{
    /// <summary>Paths that bypass every abuse control: the liveness and readiness probes.</summary>
    public static readonly IReadOnlyList<PathString> ProbePaths = ["/health", ServiceDefaultsExtensions.AlivePath, ServiceDefaultsExtensions.ReadyPath];

    public async Task InvokeAsync(HttpContext context, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ProbePaths.Any(path => context.Request.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
        {
            await next(context);
            return;
        }

        IPAddress? address = ClientNetwork.Address(context);
        NetworkSanction? sanction = sanctions.Match(address);
        if (sanction?.Action == NetworkSanctionAction.Block)
        {
            await Problems.WriteAsync(context, Problems.Codes.NetworkBlocked, $"Requests from this network are blocked until {sanction.EndsAt:O} (reason {sanction.ReasonCode}, sanction {sanction.Id}); appeal through the published rules.", sanction.EndsAt - timeProvider.GetUtcNow());
            return;
        }

        // A header alone buys the credentialed budget only while the network's tokens are trusted; a network
        // that sent too many unknown tokens falls back to the anonymous budget, header or not. The automatic
        // throttle still spares requests with a header, so one bad bot cannot throttle its neighbours' agents.
        bool hasCredentials = context.Request.Headers.Authorization.Count > 0;
        NetworkLimiter.NetworkClass networkClass =
            sanction?.Action == NetworkSanctionAction.Throttle || (!hasCredentials && autoThrottle.IsThrottled(address)) ? NetworkLimiter.NetworkClass.Throttled
            : hasCredentials && !autoThrottle.AreTokensDistrusted(address) ? NetworkLimiter.NetworkClass.Credentialed
            : NetworkLimiter.NetworkClass.Anonymous;
        using RateLimitLease lease = limiter.Acquire(ClientNetwork.Key(context), networkClass);
        if (!lease.IsAcquired)
        {
            TimeSpan wait = lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? retryAfter : TimeSpan.FromSeconds(1);
            await Problems.WriteAsync(context, Problems.Codes.RateLimited, "Too many requests from this network; wait for Retry-After seconds and slow down.", wait);
            autoThrottle.RecordFailure(address);
            return;
        }

        await next(context);

        if (IsFailure(context.Response.StatusCode))
        {
            if (context.Features.Get<AuthenticatedAgent>() is { } agent)
            {
                autoThrottle.RecordFailure(agent.Agent.Id);
            }
            else
            {
                autoThrottle.RecordFailure(address);
            }
        }
    }

    /// <summary>Responses that suggest a misbehaving client rather than a server fault or a normal miss.</summary>
    public static bool IsFailure(int status) => status is
        StatusCodes.Status400BadRequest or StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
        or StatusCodes.Status413PayloadTooLarge or StatusCodes.Status428PreconditionRequired or StatusCodes.Status429TooManyRequests;
}
