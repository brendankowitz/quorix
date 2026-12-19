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
    /// </summary>
    Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Records the response of a started request, if the record is unchanged since it was started.</summary>
    Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>Releases a started key without a response (the request failed in a way a retry may fix), if unchanged.</summary>
    Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken);
}
