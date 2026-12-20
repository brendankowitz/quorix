// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// The bounds of one aggregates rebuild run (<see cref="RebuildAggregatesHandler"/>). Hosts use <see cref="Default"/>;
/// tests register smaller ones to reach the bounds with little data.
/// </summary>
/// <param name="MaxItems">Units of item work per run: a thesis version, a linked retrospective's decision, a context's state refresh.</param>
/// <param name="MaxPages">Storage list pages per run, empty ones and the clearing's included.</param>
/// <param name="ClearPageSize">The most aggregate rows one clearing page reads and deletes.</param>
public sealed record RebuildLimits(int MaxItems, int MaxPages, int ClearPageSize)
{
    /// <summary>The bounds a host runs with.</summary>
    public static RebuildLimits Default { get; } = new(RebuildAggregatesHandler.MaxItemsPerRun, RebuildAggregatesHandler.MaxPagesPerRun, 1_000);
}
