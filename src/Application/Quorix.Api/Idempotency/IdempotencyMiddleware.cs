// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Medino;
using Quorix.Api.Contracts;
using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Application.Writes;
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

    public const int MaxKeyLength = 128;

    public static readonly TimeSpan Retention = IdempotencyRecord.Retention;

    /// <summary>How long a retry is asked to wait while the first attempt's write may still land.</summary>
    public static readonly TimeSpan ReplayWait = TimeSpan.FromMinutes(1);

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

        IdempotencyJournal journal = context.RequestServices.GetRequiredService<IdempotencyJournal>();
        journal.Begin(start.Record);
        if (start.Record.Value.Write is { } earlier && await ResumeAsync(context, journal, earlier, timeProvider))
        {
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
                if (!ReleasesKey(status, context.Response.ContentType, captured))
                {
                    bool whole = captured.Length <= IdempotentResponse.MaxBodyBytes;
                    IdempotentResponse response = new(status, whole ? context.Response.ContentType : null, whole ? [.. captured.ToArray()] : [])
                    {
                        Location = Header(context.Response.Headers.Location),
                        RetryAfter = Header(context.Response.Headers.RetryAfter),
                    };
                    completed = await CompleteAsync(journal, response, timeProvider);
                }
            }
            finally
            {
                if (!completed)
                {
                    await ReleaseAsync(journal, store, timeProvider);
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

    /// <summary>
    /// Resumes the write an earlier attempt under this key committed to, instead of running the request
    /// again with new IDs: the replay finishes a write whose home row landed (publish, projections, log)
    /// and the response is its receipt. True when this answered the request; false when the earlier write
    /// can never land (abandoned or lost a version race), and the request should run afresh.
    /// </summary>
    private static async Task<bool> ResumeAsync(HttpContext context, IdempotencyJournal journal, IdempotentWrite earlier, TimeProvider timeProvider)
    {
        IMediator mediator = context.RequestServices.GetRequiredService<IMediator>();
        IIdempotencyStore store = context.RequestServices.GetRequiredService<IIdempotencyStore>();
        QxResult<ReplayOutcome> replay;
        try
        {
            replay = await mediator.SendAsync(new ReplayAcceptedWrite(earlier.Accepted, Requeue: false), context.RequestAborted);
        }
        catch
        {
            await ReleaseAsync(journal, store, timeProvider);
            throw;
        }

        if (!replay.IsSuccess)
        {
            await ReleaseAsync(journal, store, timeProvider);
            await Problems.From(replay.Error!).ExecuteAsync(context);
            return true;
        }

        switch (replay.Value)
        {
            case ReplayOutcome.Completed:
                AcceptedWrite accepted = earlier.Accepted;
                WriteReceipt receipt = new(accepted.Node, accepted.Version, accepted.Hash, accepted.AcceptedAt, Replayed: true) { Children = earlier.Children };
                Stream original = context.Response.Body;
                using (MemoryStream captured = new())
                {
                    context.Response.Body = captured;
                    try
                    {
                        await TypedResults.Json(Wire.Response(receipt), statusCode: StatusCodes.Status201Created).ExecuteAsync(context);
                    }
                    finally
                    {
                        context.Response.Body = original;
                    }

                    await CompleteAsync(journal, new IdempotentResponse(StatusCodes.Status201Created, context.Response.ContentType, [.. captured.ToArray()]), timeProvider);
                    captured.Position = 0;
                    await captured.CopyToAsync(original, CancellationToken.None);
                }

                return true;

            case ReplayOutcome.Deferred:
                // The home row is absent but the first attempt's write may still land: answer only once it
                // has, or once it no longer can. The worker's own replay settles it in the meantime.
                await ReleaseAsync(journal, store, timeProvider);
                await Problems.WriteAsync(context, Problems.Codes.IdempotencyConflict, "The first request with this Idempotency-Key is still settling its write; retry with the same key after Retry-After.", ReplayWait);
                return true;

            default:
                // Discarded: the earlier write never landed and never will, so this request writes afresh.
                if (!await journal.TryUpdateAsync(journal.Record!.Value with { Write = null }, CancellationToken.None))
                {
                    throw new IdempotencyKeyLostException();
                }

                return false;
        }
    }

    /// <summary>
    /// True for a refusal the client can clear and then retry with the same key: a server failure, a
    /// rate limit, rules not yet acknowledged, or a standing that may be restored (suspension, an overdue
    /// retrospective). Every other answer, success or refusal, is recorded and replayed.
    /// </summary>
    private static bool ReleasesKey(int status, string? contentType, MemoryStream captured) => status switch
    {
        >= 500 or StatusCodes.Status429TooManyRequests or StatusCodes.Status428PreconditionRequired => true,
        StatusCodes.Status403Forbidden => ProblemCode(contentType, captured) is QxErrorCodes.Suspended or QxErrorCodes.RetrospectiveOverdue,
        _ => false,
    };

    // The "code" member of a problem+json body the server itself wrote; null for anything else.
    private static string? ProblemCode(string? contentType, MemoryStream captured)
    {
        if (contentType?.StartsWith("application/problem+json", StringComparison.OrdinalIgnoreCase) != true
            || captured.Length > IdempotentResponse.MaxBodyBytes)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(captured.GetBuffer().AsMemory(0, (int)captured.Length));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("code", out JsonElement code)
                && code.ValueKind == JsonValueKind.String
                    ? code.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Records the response for the retention period; false when the key was taken over meanwhile.
    private static Task<bool> CompleteAsync(IdempotencyJournal journal, IdempotentResponse response, TimeProvider timeProvider) =>
        journal.TryUpdateAsync(journal.Record!.Value with { Response = response, ExpiresAt = timeProvider.GetUtcNow() + Retention }, CancellationToken.None);

    // Frees the key for a retry: deletes the record, or, once a write was noted, ends its lease and keeps
    // the write so the retry resumes it rather than writing again.
    private static async Task ReleaseAsync(IdempotencyJournal journal, IIdempotencyStore store, TimeProvider timeProvider)
    {
        Versioned<IdempotencyRecord> current = journal.Record!;
        if (current.Value.Write is null)
        {
            await store.AbandonAsync(current.Value.AgentId, current.Value.Key, current.Version, CancellationToken.None);
        }
        else
        {
            await journal.TryUpdateAsync(current.Value with { ExpiresAt = timeProvider.GetUtcNow() }, CancellationToken.None);
        }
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
