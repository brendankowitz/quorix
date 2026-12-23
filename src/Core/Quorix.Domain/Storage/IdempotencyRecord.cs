// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A write request made under an <c>Idempotency-Key</c>: the key and request hashes, the write it
/// committed to once it got that far, and once the request finished, its response. A record without a
/// response is a request in progress, or one that failed after committing to a write and awaits a retry.
/// </summary>
/// <param name="AgentId">The agent; keys are per agent.</param>
/// <param name="Key">SHA-256 of the key the agent sent.</param>
/// <param name="RequestHash">SHA-256 over the method, target and body, so a reused key with a different request is told apart.</param>
/// <param name="StartedAt">When the first request with this key started.</param>
/// <param name="ExpiresAt">When the key may be reused.</param>
public sealed record IdempotencyRecord(QxId AgentId, ContentHash Key, ContentHash RequestHash, DateTimeOffset StartedAt, DateTimeOffset ExpiresAt)
{
    /// <summary>How long a key and its response are kept, and the longest a noted write waits for a retry.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <summary>The recorded response; null while the request is in progress.</summary>
    public IdempotentResponse? Response { get; init; }

    /// <summary>The write the request committed to, noted before its home write; null before that point.</summary>
    public IdempotentWrite? Write { get; init; }

    /// <summary>
    /// The ID the request's quota charge is made under (<see cref="IQuotaStore.TryConsumeAsync"/>), fixed before
    /// anything is charged and kept by every retry of the same request until it has a response, so all its attempts
    /// cost one unit. Null on records from before charges had IDs.
    /// </summary>
    public Guid? ChargeId { get; init; }

    /// <summary>
    /// This new record as stored when it takes over <paramref name="earlier"/>, an expired one under its key. A retry
    /// of the same request that never got a response carries on where it stopped: the noted write, the charge ID and
    /// the start time stay. From <see cref="Retention"/> after that start on, receipts of its charge may be gone: only the
    /// noted write stays then, and the charge ID and the start time are this record's. Another request, or one after a
    /// response, starts with nothing of the earlier record.
    /// </summary>
    public IdempotencyRecord TakingOver(IdempotencyRecord earlier)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        if (earlier.Response is not null || earlier.RequestHash != RequestHash || earlier is { Write: null, ChargeId: null })
        {
            return this;
        }

        return StartedAt < earlier.StartedAt + Retention
            ? this with { Write = earlier.Write, ChargeId = earlier.ChargeId ?? ChargeId, StartedAt = earlier.StartedAt }
            : this with { Write = earlier.Write };
    }

    /// <summary>True when a purge at <paramref name="now"/> may delete the record: expired, and past the time a retry may carry it on.</summary>
    public bool IsPurgeable(DateTimeOffset now) =>
        ExpiresAt <= now && (Response is not null || this is { Write: null, ChargeId: null } || StartedAt + Retention <= now);
}
