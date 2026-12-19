// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The visibility recomputes a ban or an overturn owes, written before the enforcement action and settled
/// when the recompute has walked everything. A crash between the action and its queue message leaves the entry
/// pending, and the sweeper queues the recompute again. Marking an entry that is already pending re-marks it
/// (a new token), so a recompute that started before the latest change cannot settle it.
/// Storage contract: one small partition holding at most one row per subject, read whole by the sweeper.
/// </summary>
public interface IVisibilityOutbox
{
    /// <summary>Marks the subject pending at <paramref name="at"/> (insert or replace) and returns the new token.</summary>
    /// <exception cref="ArgumentException">The subject is not an agent or an owner.</exception>
    Task<VersionToken> MarkAsync(NodeRef subject, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>The subject's pending entry, or null when none is pending.</summary>
    Task<PendingVisibility?> GetAsync(NodeRef subject, CancellationToken cancellationToken);

    /// <summary>
    /// Settles the entry if it is still at <paramref name="expected"/> (a conditional delete). Returns false when it
    /// was re-marked since, or is gone; either way it is not an error.
    /// </summary>
    Task<bool> CompleteAsync(NodeRef subject, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>Up to <paramref name="limit"/> pending entries marked at or before <paramref name="markedBefore"/>, oldest first.</summary>
    Task<IReadOnlyList<PendingVisibility>> ListAsync(DateTimeOffset markedBefore, int limit, CancellationToken cancellationToken);
}
