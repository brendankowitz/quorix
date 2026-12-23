// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Idempotency keys of write requests, per agent. Storage contract: one row per agent and key hash; start is
/// insert-if-absent (or an If-Match replace of an expired row), complete and abandon carry the row's ETag.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Claims the key for a new request. Returns <see cref="IdempotencyStart.Started"/> true with the
    /// stored record when the key was free or its earlier record had expired at <paramref name="now"/>;
    /// otherwise false with the record already there (in progress or completed). One concurrent caller wins.
    /// Taking over an expired record follows <see cref="IdempotencyRecord.TakingOver"/>: a retry of the same
    /// request that has no response yet keeps its noted write, its charge ID and its start time.
    /// </summary>
    Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a started record if it is unchanged since read: to note the write it committed to, to end
    /// its lease early, or to record its response.
    /// </summary>
    Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>Releases a started key without a response (the request failed in a way a retry may fix), if unchanged.</summary>
    Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes up to <see cref="PurgeBatch"/> of the agent's records that expired at or before
    /// <paramref name="now"/>, each only if unchanged since read; returns how many were deleted. A record
    /// that noted a write or has a charge ID, and has no response, is kept until <see cref="IdempotencyRecord.Retention"/>
    /// after it started, so a retry can still resume the write and is not charged again.
    /// </summary>
    Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The most records one purge deletes, so a purge stays a bounded side task of a request.</summary>
    public const int PurgeBatch = 100;
}
