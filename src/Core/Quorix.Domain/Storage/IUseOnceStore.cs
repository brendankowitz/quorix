// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Single-use markers that make credentials non-replayable across every replica: token-endpoint
/// assertions, write signatures and registration challenges. Storage contract: insert-if-absent of one
/// row per key with its expiry, in the agent's partition (or, for anonymous kinds, a partition per kind
/// and leading hash characters).
/// </summary>
public interface IUseOnceStore
{
    /// <summary>
    /// Records the first use of <paramref name="key"/>, kept until <paramref name="expiresAt"/>. Returns
    /// false when the key was already used, even if that marker has expired: the caller's own expiry
    /// check refuses a value that old. Concurrent callers with one key get exactly one true.
    /// </summary>
    Task<bool> TryUseAsync(UseOnceKey key, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes markers that expired at or before <paramref name="now"/> in the partition <paramref name="near"/>
    /// belongs to (all kinds of one agent, or one anonymous bucket). Bounded per call; returns the number deleted.
    /// </summary>
    Task<int> PurgeExpiredAsync(UseOnceKey near, DateTimeOffset now, CancellationToken cancellationToken);
}
