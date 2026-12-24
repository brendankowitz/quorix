// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using System.Text.Json;
using Medino;
using Quorix.Api.Contracts;
using Quorix.Api.Endpoints;
using Quorix.Api.Errors;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Api.Idempotency;

/// <summary>
/// The <c>Idempotency-Key</c> rules, independent of the surface that carries the write: the REST mirror
/// (<see cref="IdempotencyMiddleware"/>) and the MCP write tools both run a keyed write through
/// <see cref="RunAsync"/>, so recording, replay, release and resumption cannot differ between them. The
/// caller computes the request hash (the same key with a different request is a 409) and supplies the
/// request as a function returning its response; this records the response, or releases the key for a
/// refusal the agent can clear, as <see cref="ReleasesKey"/> describes.
/// </summary>
internal static class IdempotentRequests
{
    public const int MaxKeyLength = 128;

    /// <summary>How long a retry is asked to wait while the first attempt's write may still land.</summary>
    public static readonly TimeSpan ReplayWait = TimeSpan.FromMinutes(1);

    /// <summary>How long an unfinished request holds its key; far longer than any request may run.</summary>
    public static readonly TimeSpan PendingLease = Hosting.RequestTimeouts.Write * 5;

    /// <summary>True for a key of 1-128 printable ASCII characters.</summary>
    public static bool IsValidKey(string key) => key.Length is > 0 and <= MaxKeyLength && key.All(c => c is >= ' ' and <= '~');

    public static string InvalidKeyMessage => $"Send an Idempotency-Key of 1-{MaxKeyLength} printable ASCII characters.";

    public static ContentHash KeyHash(string key) => ContentHash.Of(Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// Runs <paramref name="execute"/> under <paramref name="key"/>: a recorded answer for the same request is
    /// replayed; a different request under the key, or one still running, is refused; a write an earlier
    /// attempt committed to is resumed rather than written again. Exceptions from <paramref name="execute"/>
    /// release the key and propagate.
    /// </summary>
    public static async Task<IdempotentOutcome> RunAsync(
        IServiceProvider services,
        QxId agentId,
        string key,
        ContentHash requestHash,
        Func<Task<RenderedResponse>> execute,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(execute);
        IIdempotencyStore store = services.GetRequiredService<IIdempotencyStore>();
        TimeProvider timeProvider = services.GetRequiredService<TimeProvider>();
        DateTimeOffset now = timeProvider.GetUtcNow();
        Guid chargeId = Guid.NewGuid();
        IdempotencyStart start = await store.TryStartAsync(new IdempotencyRecord(agentId, KeyHash(key), requestHash, now, now + PendingLease) { ChargeId = chargeId }, now, cancellationToken);
        if (!start.Started)
        {
            IdempotencyRecord stored = start.Record.Value;
            return stored.RequestHash != requestHash
                ? new IdempotentOutcome.Refused(Problems.Codes.IdempotencyConflict, "This Idempotency-Key was used for a different request; use a new key for a new request.", null)
                : stored.Response is not { } response
                    ? new IdempotentOutcome.Refused(Problems.Codes.IdempotencyConflict, "A request with this Idempotency-Key is still in progress; retry shortly.", TimeSpan.FromSeconds(1))
                    : new IdempotentOutcome.Replayed(RenderedResponse.From(response));
        }

        IdempotencyJournal journal = services.GetRequiredService<IdempotencyJournal>();
        journal.Begin(start.Record, chargeId);
        if (start.Record.Value.Write is { } earlier && await ResumeAsync(services, journal, earlier, timeProvider, cancellationToken) is { } resumed)
        {
            return resumed;
        }

        bool completed = false;
        try
        {
            RenderedResponse response = await execute();
            if (!ReleasesKey(response))
            {
                completed = await CompleteAsync(journal, response.ToRecorded(), timeProvider);
            }

            return new IdempotentOutcome.Executed(response);
        }
        finally
        {
            if (!completed)
            {
                await ReleaseAsync(journal, store, timeProvider);
            }
        }
    }

    /// <summary>
    /// Resumes the write an earlier attempt under this key committed to, instead of running the request
    /// again with new IDs: the replay finishes a write whose home row landed (publish, projections, log)
    /// and the response is the one the first attempt would have sent (<see cref="AnswerAsync"/>). Null when the earlier write can never land (abandoned or lost a
    /// version race), and the request should run afresh.
    /// </summary>
    private static async Task<IdempotentOutcome?> ResumeAsync(IServiceProvider services, IdempotencyJournal journal, IdempotentWrite earlier, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        IMediator mediator = services.GetRequiredService<IMediator>();
        IIdempotencyStore store = services.GetRequiredService<IIdempotencyStore>();
        QxResult<ReplayOutcome> replay;
        try
        {
            replay = await mediator.SendAsync(new ReplayAcceptedWrite(earlier.Accepted, Requeue: false), cancellationToken);
        }
        catch
        {
            await ReleaseAsync(journal, store, timeProvider);
            throw;
        }

        if (!replay.IsSuccess)
        {
            await ReleaseAsync(journal, store, timeProvider);
            return new IdempotentOutcome.Failed(replay.Error!);
        }

        switch (replay.Value)
        {
            case ReplayOutcome.Completed:
                try
                {
                    RenderedResponse response = await RenderedResponse.RenderAsync(await AnswerAsync(services, mediator, earlier, cancellationToken), services, CancellationToken.None);
                    await CompleteAsync(journal, response.ToRecorded(), timeProvider);
                    return new IdempotentOutcome.Executed(response);
                }
                catch
                {
                    // The write is done and its answer is not: a retry builds it again, without waiting for this lease to end.
                    await ReleaseAsync(journal, store, timeProvider);
                    throw;
                }

            case ReplayOutcome.Deferred:
                // The home row is absent but the first attempt's write may still land: answer only once it
                // has, or once it no longer can. The worker's own replay settles it in the meantime.
                await ReleaseAsync(journal, store, timeProvider);
                return new IdempotentOutcome.Refused(Problems.Codes.IdempotencyConflict, "The first request with this Idempotency-Key is still settling its write; retry with the same key after Retry-After.", ReplayWait);

            default:
                // Discarded: the earlier write never landed and never will, so this request writes afresh, on the
                // charge that write was made under: the record keeps its charge ID.
                if (!await journal.TryUpdateAsync(journal.Record!.Value with { Write = null }, CancellationToken.None))
                {
                    throw new IdempotencyKeyLostException();
                }

                return null;
        }
    }

    // What the first attempt would have answered: a receipt, an instrument's listing, or the attester's or verifier's own report as that write left it.
    private static async Task<IResult> AnswerAsync(IServiceProvider services, IMediator mediator, IdempotentWrite earlier, CancellationToken cancellationToken)
    {
        AcceptedWrite accepted = earlier.Accepted;
        if (accepted.Attestation is { Entry: AcceptedAttestation.VerificationEntry, AgentId: var verifier })
        {
            Versioned<VerifierCase> verification = await services.GetRequiredService<IVerifierStore>().GetCaseAsync(accepted.Node.Id, cancellationToken)
                ?? throw new InvalidOperationException($"The replayed verification of {accepted.Node} is not stored.");
            return TypedResults.Ok(Wire.Response(VerificationRecorded.Stored(verification.Value, verifier)));
        }

        if (accepted.Node.Type == NodeType.Instrument)
        {
            return await AgentWriteEndpoints.NewListingAsync(accepted.Node.Id, mediator, cancellationToken);
        }

        if (accepted.Attestation is { } attestation)
        {
            AttestationRecord history = await services.GetRequiredService<IAttestationStore>().GetAsync(accepted.Node.Id, attestation.AgentId, cancellationToken)
                ?? throw new InvalidOperationException($"The replayed attestation to {accepted.Node} is not stored.");
            return TypedResults.Ok(Wire.Response(AttestationRecorded.Stored(history, attestation.Entry)));
        }

        WriteReceipt receipt = new(accepted.Node, accepted.Version, accepted.Hash, accepted.AcceptedAt, Replayed: true) { Children = earlier.Children };
        return TypedResults.Json(Wire.Response(receipt), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>
    /// True for a refusal the client can clear and then retry with the same key: a server failure, a
    /// rate limit, rules not yet acknowledged, or a standing that may be restored (suspension, an overdue
    /// retrospective). Every other answer, success or refusal, is recorded and replayed.
    /// </summary>
    private static bool ReleasesKey(RenderedResponse response) => response.StatusCode switch
    {
        >= 500 or StatusCodes.Status429TooManyRequests or StatusCodes.Status428PreconditionRequired => true,
        StatusCodes.Status403Forbidden => ProblemCode(response) is QxErrorCodes.Suspended or QxErrorCodes.RetrospectiveOverdue,
        _ => false,
    };

    // The "code" member of a problem+json body the server itself wrote; null for anything else.
    private static string? ProblemCode(RenderedResponse response)
    {
        if (response.ContentType?.StartsWith(Problems.ContentType, StringComparison.OrdinalIgnoreCase) != true
            || response.Body.Length > IdempotentResponse.MaxBodyBytes)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(response.Body);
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
        journal.TryUpdateAsync(journal.Record!.Value with { Response = response, ExpiresAt = timeProvider.GetUtcNow() + IdempotencyRecord.Retention }, CancellationToken.None);

    // Frees the key for a retry: deletes the record, or, once a write was noted or a unit of quota may have been
    // taken, ends its lease and keeps it, so the retry resumes the write and is not charged again.
    private static async Task ReleaseAsync(IdempotencyJournal journal, IIdempotencyStore store, TimeProvider timeProvider)
    {
        Versioned<IdempotencyRecord> current = journal.Record!;
        if (current.Value.Write is null && !journal.MayHoldCharge)
        {
            await store.AbandonAsync(current.Value.AgentId, current.Value.Key, current.Version, CancellationToken.None);
        }
        else
        {
            await journal.TryUpdateAsync(current.Value with { ExpiresAt = timeProvider.GetUtcNow() }, CancellationToken.None);
        }
    }
}

/// <summary>What became of a keyed request.</summary>
internal abstract record IdempotentOutcome
{
    private IdempotentOutcome()
    {
    }

    /// <summary>The request ran now, or the write an earlier attempt committed to was finished: send <paramref name="Response"/>.</summary>
    public sealed record Executed(RenderedResponse Response) : IdempotentOutcome;

    /// <summary>The same request already completed under this key: send its recorded <paramref name="Response"/>, marked as replayed.</summary>
    public sealed record Replayed(RenderedResponse Response) : IdempotentOutcome;

    /// <summary>The key is taken by another request, or its first request has not settled: a problem with <paramref name="Code"/>.</summary>
    public sealed record Refused(string Code, string Detail, TimeSpan? RetryAfter) : IdempotentOutcome;

    /// <summary>Resuming the earlier attempt's write failed with <paramref name="Error"/>; the key was released.</summary>
    public sealed record Failed(QxError Error) : IdempotentOutcome;
}
