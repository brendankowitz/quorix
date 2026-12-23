// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// The bounds of one aggregates rebuild run (<see cref="RebuildAggregatesHandler"/>). Hosts use <see cref="Default"/>;
/// tests register smaller ones to reach the bounds with little data.
/// </summary>
/// <param name="MaxItems">Units of item work per run: a thesis version, an attester or tally recounted, an attester listed, a linked retrospective's decision, a context's state refresh.</param>
/// <param name="MaxPages">Storage list pages per run, empty ones, the clearing's and the steps of a claim's recount that found a report included.</param>
/// <param name="ClearPageSize">The most aggregate rows one clearing page reads and deletes.</param>
public sealed record RebuildLimits(int MaxItems, int MaxPages, int ClearPageSize)
{
    /// <summary>The job's replica timeout when the host is not given one: what infra/main.bicep deploys.</summary>
    public static readonly TimeSpan DefaultJobTimeout = TimeSpan.FromSeconds(1800);

    /// <summary>How much longer than the job's timeout the rebuild lease lasts.</summary>
    public static readonly TimeSpan LeaseMargin = TimeSpan.FromMinutes(5);

    /// <summary>The bounds a host runs with.</summary>
    public static RebuildLimits Default { get; } = new(RebuildAggregatesHandler.MaxItemsPerRun, RebuildAggregatesHandler.MaxPagesPerRun, 1_000);

    /// <summary>Steps of claims' recounts per run; a claim nobody reported on takes one, and no page.</summary>
    public int MaxRecounts { get; init; } = RebuildAggregatesHandler.MaxRecountsPerRun;

    /// <summary>
    /// The longest one execution may run before the platform stops it: the Container Apps job's replica timeout
    /// (<c>AggregatesRebuild:TimeoutSeconds</c>, set from the same value in infra/main.bicep).
    /// </summary>
    public TimeSpan JobTimeout { get; init; } = DefaultJobTimeout;

    /// <summary>
    /// How long the rebuild lease lasts unless renewed: longer than <see cref="JobTimeout"/>, so another execution can
    /// take it over only once the execution that held it has been stopped, never while that one can still write.
    /// </summary>
    public TimeSpan LeaseDuration => JobTimeout + LeaseMargin;
}
