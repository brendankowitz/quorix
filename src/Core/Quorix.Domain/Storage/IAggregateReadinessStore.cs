// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Which aggregate families are authoritative, the rebuild passes in progress, and the aggregates reset. Kept apart from
/// the aggregates themselves, so a reset can close every family before it clears them. In shared storage every family
/// starts closed: it opens only when a rebuild pass over it completes with no item failure (on an empty account a pass
/// completes in one run), never because the data looks empty, and closes again only through a reset. Only a store whose
/// data lives and dies with one process (the in-memory adapter) starts with every family ready, since nothing written
/// before the aggregates existed, or by another replica, can be in it.
/// </summary>
public interface IAggregateReadinessStore
{
    /// <summary>The families whose last rebuild pass completed with no item failure, and that no reset has closed since.</summary>
    Task<IReadOnlySet<AggregateFamily>> GetReadyAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The reset epoch: moved on by every reset as it begins (<see cref="BeginResetAsync"/>) and again, once, when it
    /// clears the aggregates (<see cref="ClearAggregatesAsync"/>). Anything vouched for in an earlier epoch (a pass, a
    /// learning's completeness mark, including one written over tallies the clearing took) is void, whatever table it
    /// landed in.
    /// </summary>
    Task<long> GetEpochAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The reset epoch (<see cref="GetEpochAsync"/>) and whether a reset is in progress, read together: while one is,
    /// the aggregates may be deleted at any moment (<see cref="ClearAggregatesAsync"/>), so readers read nothing of them.
    /// </summary>
    Task<AggregateResetState> GetResetStateAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The pass of <paramref name="job"/> in progress, or a new one started at <paramref name="at"/> when none is
    /// (insert-if-absent, so two runs starting together get the same pass). Null while a reset is in progress: no pass
    /// runs then. A pass begun before the last reset is ended and a new one begun.
    /// </summary>
    Task<RebuildPass?> BeginPassAsync(string job, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Records that an item of <paramref name="pass"/> failed on its own data: the pass carries on, but its completion
    /// makes no family ready (<see cref="FinishPassAsync"/>). Kept across runs; nothing when the pass is no longer the one in progress.
    /// </summary>
    Task RecordPassFailureAsync(string job, RebuildPass pass, CancellationToken cancellationToken);

    /// <summary>
    /// Records that <paramref name="pass"/> of <paramref name="job"/> completed and ends it, so the job's next run starts a
    /// new one. If it is still the pass in progress, recorded no item failure and no reset began since it did, marks
    /// <paramref name="families"/> ready in the same atomic write. Returns true when the families were marked ready.
    /// </summary>
    Task<bool> FinishPassAsync(string job, RebuildPass pass, IReadOnlyCollection<AggregateFamily> families, CancellationToken cancellationToken);

    /// <summary>
    /// Starts a reset of the aggregates, or returns the one in progress: in one atomic write every family is closed and
    /// every pass ended, and no pass can begin or finish until <see cref="EndResetAsync"/>. Returns when the reset began
    /// (the first call's <paramref name="at"/>), so the caller can wait out readers' cached readiness before clearing.
    /// </summary>
    Task<DateTimeOffset> BeginResetAsync(DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every maintained aggregate (track-record tallies and contribution rows, direction entries, learning
    /// evidence decisions, tallies and marks); only during a reset. Returns false when the clearing is still under way
    /// (the storage service is still deleting, or another execution holds the clearing): call again later. One execution
    /// at a time clears, and only after checking under its ownership that the reset is still the one in progress; the
    /// clearing moves the epoch on once. Idempotent.
    /// </summary>
    /// <exception cref="InvalidOperationException">No reset is in progress.</exception>
    Task<bool> ClearAggregatesAsync(CancellationToken cancellationToken);

    /// <summary>Ends the reset in progress, if any: rebuild passes may begin again. The families stay closed until they complete.</summary>
    /// <exception cref="InvalidOperationException">The reset in progress has not cleared the aggregates yet.</exception>
    Task EndResetAsync(CancellationToken cancellationToken);
}

/// <summary>What <see cref="IAggregateReadinessStore.GetResetStateAsync"/> read.</summary>
/// <param name="Epoch">The reset epoch.</param>
/// <param name="Resetting">True while a reset is in progress, from its beginning to its end.</param>
public readonly record struct AggregateResetState(long Epoch, bool Resetting);
