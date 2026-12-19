// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The visibility walks still owed, one obligation per subject and cause (<see cref="VisibilityMark"/>). An
/// enforcement action marks its subject before it is recorded; a walk marks each child it fans out to before
/// queueing it, and settles its own mark last. The sweep queues obligations whose walk was lost again, and drops
/// one whose cause never landed. Every agent or owner ever marked is also kept in a registry that is never
/// pruned, for a rebuild (<see cref="ListSubjectsAsync"/>).
/// Storage contract: one partition of obligations, paged in key order, and one registry partition.
/// </summary>
public interface IVisibilityOutbox
{
    /// <summary>
    /// Marks the obligation pending from <paramref name="at"/>: a new one at <see cref="VisibilityMark.FirstGeneration"/>,
    /// or an existing one again with its generation increased, its attempts cleared and <paramref name="confirmed"/> added (once confirmed,
    /// it stays so). An agent or owner subject is also recorded in the registry.
    /// </summary>
    /// <exception cref="ArgumentException">The subject cannot be walked (<see cref="VisibilityWork.IsWalkable"/>).</exception>
    Task<VisibilityMark> MarkAsync(NodeRef subject, VisibilityCause? cause, bool confirmed, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>The obligation, or null when none is pending.</summary>
    Task<PendingVisibility?> GetAsync(NodeRef subject, VisibilityCause? cause, CancellationToken cancellationToken);

    /// <summary>
    /// Settles the obligation if it is still at <paramref name="mark"/>'s generation. Returns false when it was
    /// marked again since, or is gone; neither is an error.
    /// </summary>
    Task<bool> CompleteAsync(VisibilityMark mark, CancellationToken cancellationToken);

    /// <summary>
    /// Counts one more sweep attempt and sets when the next may be made, if the row is still at
    /// <paramref name="pending"/>'s version. Returns false when it changed or is gone.
    /// </summary>
    Task<bool> DeferAsync(PendingVisibility pending, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);

    /// <summary>One page of the pending obligations in a stable key order.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<PendingVisibility>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>One page of every agent or owner ever marked, settled or not, in a stable key order.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<NodeRef>> ListSubjectsAsync(int limit, string? continuationToken, CancellationToken cancellationToken);
}
