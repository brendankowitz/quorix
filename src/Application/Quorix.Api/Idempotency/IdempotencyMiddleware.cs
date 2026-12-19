// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Idempotency;

/// <summary>
/// <c>Idempotency-Key</c> on agent writes (draft-ietf-httpapi-idempotency-key-header). The key (1-128
/// printable ASCII characters) is stored per agent, hashed, for 24 hours with a hash of the request
/// (method, target and body). The same key and request returns the recorded response with
/// <c>Idempotent-Replayed: true</c>; the same key with another request, or while the first is still
/// running, is a 409. A 5xx, a 429, a 428 (rules not acknowledged) or a 403 for a standing the agent can
/// restore (<c>suspended</c>, <c>retrospective_overdue</c>) releases the key so a retry runs again; every
/// other response, refusals included, is replayed. While a request runs, its
/// record holds the key for <see cref="PendingLease"/> only: if the process dies mid-request, the key
/// frees itself and the client's retry runs instead of meeting 409 for a day. The lease is five times
/// the server's write deadline (<see cref="Hosting.RequestTimeouts.Write"/>), which cancels the request,
/// so a retry cannot take over a key whose first request is still writing. A replay carries the recorded
/// <c>Location</c> and <c>Retry-After</c>; a response body over 32 KiB is not kept, and its replay carries
/// the status and those headers only. The key is optional.
/// </summary>
public sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public const string HeaderName = "Idempotency-Key";

    public const string ReplayedHeader = "Idempotent-Replayed";

    public const int MaxKeyLength = IdempotentRequests.MaxKeyLength;

    public static readonly TimeSpan Retention = IdempotencyRecord.Retention;

    /// <summary>How long a retry is asked to wait while the first attempt's write may still land.</summary>
    public static readonly TimeSpan ReplayWait = IdempotentRequests.ReplayWait;

    /// <summary>How long an unfinished request holds its key; far longer than any request may run.</summary>
    public static readonly TimeSpan PendingLease = IdempotentRequests.PendingLease;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? key = context.Request.Headers[HeaderName];
        if (key is null
            || context.GetEndpoint()?.Metadata.GetMetadata<IdempotentWriteAttribute>() is null
            || context.Features.Get<AuthenticatedAgent>() is not { } caller)
        {
            await next(context);
            return;
        }

        if (!IdempotentRequests.IsValidKey(key))
        {
            await Problems.WriteAsync(context, "invalid", IdempotentRequests.InvalidKeyMessage);
            return;
        }

        BufferedBody? body = await BufferedBody.ReadAsync(context);
        if (body is null)
        {
            return;
        }

        ContentHash requestHash = ContentHash.Of([.. Encoding.UTF8.GetBytes($"{context.Request.Method}\n{context.Request.Path}{context.Request.QueryString}\n"), .. body.Bytes]);
        Stream original = context.Response.Body;
        using MemoryStream captured = new();
        IdempotentOutcome outcome;
        bool ran = false;
        try
        {
            outcome = await IdempotentRequests.RunAsync(context.RequestServices, caller.Agent.Id, key, requestHash, async () =>
            {
                ran = true;
                context.Response.Body = captured;
                await next(context);
                return new RenderedResponse(
                    context.Response.StatusCode,
                    context.Response.ContentType,
                    captured.ToArray(),
                    RenderedResponse.Header(context.Response.Headers.RetryAfter),
                    RenderedResponse.Header(context.Response.Headers.Location));
            }, context.RequestAborted);
        }
        finally
        {
            // Restored whatever happened above, so the exception handler can write its own response.
            context.Response.Body = original;
        }

        switch (outcome)
        {
            case IdempotentOutcome.Executed when ran:
                // The request ran here and set its status and headers: send the body it wrote.
                captured.Position = 0;
                await captured.CopyToAsync(original, CancellationToken.None);
                break;
            case IdempotentOutcome.Executed executed:
                await WriteAsync(context, executed.Response, replayed: false);
                break;
            case IdempotentOutcome.Replayed replayed:
                await WriteAsync(context, replayed.Response, replayed: true);
                break;
            case IdempotentOutcome.Refused refused:
                await Problems.WriteAsync(context, refused.Code, refused.Detail, refused.RetryAfter);
                break;
            case IdempotentOutcome.Failed failed:
                await Problems.From(failed.Error).ExecuteAsync(context);
                break;
        }
    }

    private static async Task WriteAsync(HttpContext context, RenderedResponse response, bool replayed)
    {
        context.Response.StatusCode = response.StatusCode;
        context.Response.ContentType = response.ContentType;
        if (replayed)
        {
            context.Response.Headers[ReplayedHeader] = "true";
        }

        if (response.Location is { } location)
        {
            context.Response.Headers.Location = location;
        }

        if (response.RetryAfter is { } retryAfter)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        await context.Response.Body.WriteAsync(response.Body, context.RequestAborted);
    }
}
