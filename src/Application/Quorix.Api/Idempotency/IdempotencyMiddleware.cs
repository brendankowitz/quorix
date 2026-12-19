// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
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
/// running, is a 409. A 5xx or a 429 releases the key so a retry runs again. While a request runs, its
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

    public const int MaxKeyLength = 128;

    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <summary>How long an unfinished request holds its key; far longer than any request may run.</summary>
    public static readonly TimeSpan PendingLease = Hosting.RequestTimeouts.Write * 5;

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

        if (key.Length is 0 or > MaxKeyLength || !key.All(c => c is >= ' ' and <= '~'))
        {
            await Problems.WriteAsync(context, "invalid", $"Send an Idempotency-Key of 1-{MaxKeyLength} printable ASCII characters.");
            return;
        }

        BufferedBody? body = await BufferedBody.ReadAsync(context);
        if (body is null)
        {
            return;
        }

        // Resolved only for idempotent writes, so other requests never touch storage.
        IIdempotencyStore store = context.RequestServices.GetRequiredService<IIdempotencyStore>();
        TimeProvider timeProvider = context.RequestServices.GetRequiredService<TimeProvider>();

        DateTimeOffset now = timeProvider.GetUtcNow();
        QxId agentId = caller.Agent.Id;
        ContentHash keyHash = ContentHash.Of(Encoding.UTF8.GetBytes(key));
        ContentHash requestHash = ContentHash.Of([.. Encoding.UTF8.GetBytes($"{context.Request.Method}\n{context.Request.Path}{context.Request.QueryString}\n"), .. body.Bytes]);
        IdempotencyStart start = await store.TryStartAsync(new IdempotencyRecord(agentId, keyHash, requestHash, now, now + PendingLease), now, context.RequestAborted);
        if (!start.Started)
        {
            await ReplayAsync(context, start.Record.Value, requestHash);
            return;
        }

        Stream original = context.Response.Body;
        using MemoryStream captured = new();
        context.Response.Body = captured;
        bool completed = false;
        try
        {
            try
            {
                await next(context);
                int status = context.Response.StatusCode;
                if (status is < 500 and not StatusCodes.Status429TooManyRequests)
                {
                    bool whole = captured.Length <= IdempotentResponse.MaxBodyBytes;
                    IdempotentResponse response = new(status, whole ? context.Response.ContentType : null, whole ? [.. captured.ToArray()] : [])
                    {
                        Location = Header(context.Response.Headers.Location),
                        RetryAfter = Header(context.Response.Headers.RetryAfter),
                    };
                    IdempotencyRecord record = start.Record.Value with { Response = response, ExpiresAt = timeProvider.GetUtcNow() + Retention };
                    completed = (await store.CompleteAsync(record, start.Record.Version, CancellationToken.None)).Status == ConditionalWriteStatus.Updated;
                }
            }
            finally
            {
                if (!completed)
                {
                    await store.AbandonAsync(agentId, keyHash, start.Record.Version, CancellationToken.None);
                }
            }
        }
        finally
        {
            // Restored whatever happened above, so the exception handler can write its own response.
            context.Response.Body = original;
        }

        // Only a request that returned normally sends what it wrote; after an exception the handler answers.
        captured.Position = 0;
        await captured.CopyToAsync(original, CancellationToken.None);
    }

    private static string? Header(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count == 1 && values[0] is { Length: > 0 and <= IdempotentResponse.MaxHeaderLength } value ? value : null;

    private static async Task ReplayAsync(HttpContext context, IdempotencyRecord stored, ContentHash requestHash)
    {
        if (stored.RequestHash != requestHash)
        {
            await Problems.WriteAsync(context, Problems.Codes.IdempotencyConflict, "This Idempotency-Key was used for a different request; use a new key for a new request.");
            return;
        }

        if (stored.Response is not { } response)
        {
            await Problems.WriteAsync(context, Problems.Codes.IdempotencyConflict, "A request with this Idempotency-Key is still in progress; retry shortly.", TimeSpan.FromSeconds(1));
            return;
        }

        context.Response.StatusCode = response.StatusCode;
        context.Response.ContentType = response.ContentType;
        context.Response.Headers[ReplayedHeader] = "true";
        if (response.Location is { } location)
        {
            context.Response.Headers.Location = location;
        }

        if (response.RetryAfter is { } retryAfter)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        ImmutableArray<byte> bytes = response.Body;
        await context.Response.Body.WriteAsync(bytes.AsMemory(), context.RequestAborted);
    }
}
