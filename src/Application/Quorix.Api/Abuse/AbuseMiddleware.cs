// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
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
/// tokens are trusted (<see cref="AutoThrottle.AreTokensDistrusted"/>) and never on an anonymous endpoint, so it runs
/// after routing; and after the request (also when it threw, by the status the exception handler will write) counts a failure response against the agent when one was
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

        // Only a Bearer header, the one scheme the API accepts, can buy the credentialed budget, and only while
        // the network's tokens are trusted: unknown tokens are counted by the token handler, and a network that
        // sent too many falls back to the anonymous budget. Any other scheme is anonymous traffic, and so is every
        // request for an anonymous endpoint, where the token handler never checks the header. The
        // automatic throttle spares Bearer requests, so one bad bot cannot throttle its neighbours' agents.
        bool hasBearer = HasBearer(context.Request) && context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is null;
        bool moderatorThrottle = sanction?.Action == NetworkSanctionAction.Throttle;
        NetworkLimiter.NetworkClass networkClass =
            moderatorThrottle || (!hasBearer && autoThrottle.IsThrottled(address)) ? NetworkLimiter.NetworkClass.Throttled
            : hasBearer && !autoThrottle.AreTokensDistrusted(address) ? NetworkLimiter.NetworkClass.Credentialed
            : NetworkLimiter.NetworkClass.Anonymous;

        // A moderator throttle shares one strict window across the whole sanctioned network, so rotating
        // addresses inside it gains nothing; every other window is per client network.
        string partition = moderatorThrottle ? "sanction:" + sanction!.Network : ClientNetwork.Key(context);
        using RateLimitLease lease = limiter.Acquire(partition, networkClass);
        if (!lease.IsAcquired)
        {
            TimeSpan wait = lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter) ? retryAfter : TimeSpan.FromSeconds(1);
            await Problems.WriteAsync(context, Problems.Codes.RateLimited, "Too many requests from this network; wait for Retry-After seconds and slow down.", wait);
            autoThrottle.RecordFailure(address);
            return;
        }

        try
        {
            await next(context);
        }
        catch (Exception exception)
        {
            // The exception handler, outside this middleware, writes the response only after this frame has
            // unwound, so count the status it will answer with (malformed JSON is a 400) unless a response
            // already started, which keeps its own status.
            RecordFailure(context, address, context.Response.HasStarted ? context.Response.StatusCode : ApiExceptionHandler.StatusFor(exception));
            throw;
        }

        RecordFailure(context, address, context.Response.StatusCode);
    }

    private void RecordFailure(HttpContext context, IPAddress? address, int status)
    {
        if (!IsFailure(status))
        {
            return;
        }

        if (context.Features.Get<AuthenticatedAgent>() is { } agent)
        {
            autoThrottle.RecordFailure(agent.Agent.Id);
        }
        else if (status == StatusCodes.Status400BadRequest && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
        {
            // A public read with a malformed filter or cursor. The website reads for all its visitors from one address,
            // so counting these would let one visitor's bad links slow the site for everyone. The read has used up one
            // request of the network's rate limit, and passing that limit does count.
        }
        else
        {
            autoThrottle.RecordFailure(address);
        }
    }

    /// <summary>True when the request carries exactly one Authorization header with the Bearer scheme.</summary>
    public static bool HasBearer(HttpRequest request) =>
        request.Headers.Authorization is { Count: 1 } values && values[0] is { } value && value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

    /// <summary>Responses that suggest a misbehaving client rather than a server fault or a normal miss.</summary>
    public static bool IsFailure(int status) => status is
        StatusCodes.Status400BadRequest or StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
        or StatusCodes.Status413PayloadTooLarge or StatusCodes.Status428PreconditionRequired or StatusCodes.Status429TooManyRequests;
}
