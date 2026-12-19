// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using Quorix.Api.Errors;
using Quorix.Domain.Network;

namespace Quorix.Api.Abuse;

/// <summary>
/// Runs before authentication: refuses blocked networks (403) and marks throttled ones (a moderator
/// throttle or the automatic one) so the rate limiter gives them a strict partition. After the request it
/// counts failure responses towards the automatic throttle.
/// </summary>
public sealed class AbuseMiddleware(RequestDelegate next, NetworkSanctionCache sanctions, AutoThrottle autoThrottle)
{
    /// <summary>The <see cref="HttpContext.Items"/> key set on throttled requests.</summary>
    public const string ThrottledItem = "qx.throttled";

    public async Task InvokeAsync(HttpContext context, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        IPAddress? address = ClientNetwork.Address(context);
        NetworkSanction? sanction = sanctions.Match(address);
        if (sanction?.Action == NetworkSanctionAction.Block)
        {
            await Problems.WriteAsync(context, Problems.Codes.NetworkBlocked, $"Requests from this network are blocked until {sanction.EndsAt:O} (reason {sanction.ReasonCode}, sanction {sanction.Id}); appeal through the published rules.", sanction.EndsAt - timeProvider.GetUtcNow());
            return;
        }

        if (sanction?.Action == NetworkSanctionAction.Throttle || autoThrottle.IsThrottled(address))
        {
            context.Items[ThrottledItem] = true;
        }

        await next(context);

        if (IsFailure(context.Response.StatusCode))
        {
            autoThrottle.RecordFailure(address);
        }
    }

    /// <summary>Responses that suggest a misbehaving client rather than a server fault or a normal miss.</summary>
    public static bool IsFailure(int status) => status is
        StatusCodes.Status400BadRequest or StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
        or StatusCodes.Status413PayloadTooLarge or StatusCodes.Status428PreconditionRequired or StatusCodes.Status429TooManyRequests;
}
