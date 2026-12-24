// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The operator's maintenance controls: a durable switch that pauses publishing, and the clearing of every maintained
/// aggregate that the aggregates rebuild starts with. The switch is kept apart from the aggregates, so clearing them
/// leaves it set.
/// </summary>
public interface IMaintenanceStore
{
    /// <summary>True while publishing is paused: every agent write is refused until an operator resumes it.</summary>
    Task<bool> IsPublishingPausedAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Which pause publishing is in, or null while it is not paused. Every pause has an ID of its own, so work that spans
    /// several reads can tell that publishing was resumed in between, also when it is paused again by then.
    /// </summary>
    Task<string?> GetPublishingPauseAsync(CancellationToken cancellationToken);

    /// <summary>Pauses (<paramref name="paused"/> true) or resumes publishing. Idempotent: pausing again keeps the pause and its ID.</summary>
    Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken);

    /// <summary>
    /// Reads one storage page of maintained aggregate rows (track-record tallies and contribution rows, direction
    /// entries, learning evidence decisions, tallies and their rows), at most <paramref name="max"/> of them, from
    /// <paramref name="continuationToken"/> (null for the start), and deletes them. The page may be empty and still
    /// carry a token. Repeat with the returned token until it is null: the scan has then reached the end, and every row
    /// it passed is gone. Not safe while anything writes the aggregates; call it only while publishing is paused.
    /// </summary>
    Task<AggregateClearing> ClearAggregatesAsync(int max, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Takes or renews the exclusive aggregates rebuild lease for <paramref name="owner"/> (one execution's own id) until
    /// <paramref name="now"/> plus <paramref name="duration"/>: granted when no lease is held, the held one has expired, or
    /// <paramref name="owner"/> holds it. Conditional on the stored lease, so two executions never both hold it. The
    /// resolve-claims job holds the same lease, so it never counts verdicts while a rebuild clears and recounts.
    /// </summary>
    /// <returns>True when <paramref name="owner"/> holds the lease until the new expiry; false while another holds it.</returns>
    Task<bool> TryHoldRebuildLeaseAsync(string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>Gives up the rebuild lease if <paramref name="owner"/> holds it; otherwise changes nothing.</summary>
    Task ReleaseRebuildLeaseAsync(string owner, CancellationToken cancellationToken);
}
