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

    /// <summary>Pauses (<paramref name="paused"/> true) or resumes publishing. Idempotent.</summary>
    Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes up to about <paramref name="max"/> maintained aggregate rows (track-record tallies and contribution rows,
    /// direction entries, learning evidence decisions, tallies and their rows) and returns how many it found to delete: 0
    /// once none is left, so a caller repeats it until then. Not safe while anything writes the aggregates; call it only while publishing is paused.
    /// </summary>
    Task<int> ClearAggregatesAsync(int max, CancellationToken cancellationToken);
}
