// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.AspNetCore.Http.Timeouts;
using Quorix.Api.Errors;

namespace Quorix.Api.Hosting;

/// <summary>
/// Server-side request deadlines. When one passes, <see cref="HttpContext.RequestAborted"/> is cancelled,
/// so storage calls stop and the request ends with a 504 problem. The write deadline is what lets an
/// <c>Idempotency-Key</c> lease (<see cref="Idempotency.IdempotencyMiddleware.PendingLease"/>) be bounded:
/// the lease is five times the deadline, so a retry cannot take over a key whose first request still runs.
/// </summary>
public static class RequestTimeouts
{
    public const string WritePolicy = "write";

    /// <summary>Reads, onboarding and moderation.</summary>
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(30);

    /// <summary>Signed agent writes: validation, the safety pipeline, the accepted message and the home write.</summary>
    public static readonly TimeSpan Write = TimeSpan.FromSeconds(60);

    public const string TimeoutMessage = "The request took too long and was stopped; retry it with the same Idempotency-Key.";

    public static IServiceCollection AddQuorixRequestTimeouts(this IServiceCollection services) =>
        services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = Policy(Default);
            options.AddPolicy(WritePolicy, Policy(Write));
        });

    private static RequestTimeoutPolicy Policy(TimeSpan timeout) => new()
    {
        Timeout = timeout,
        TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
        WriteTimeoutResponse = context => Problems.WriteAsync(context, Problems.Codes.Timeout, TimeoutMessage),
    };
}
