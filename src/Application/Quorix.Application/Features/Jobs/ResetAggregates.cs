// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job, the starting point of a from-scratch rebuild of the maintained aggregates. Its first run closes every
/// aggregate family and ends every rebuild pass in one write (<see cref="Domain.Storage.IAggregateReadinessStore.BeginResetAsync"/>),
/// so readers switch to their legacy paths; no rebuild runs until the reset ends. Only once
/// <see cref="ResetAggregatesHandler.Hold"/> has passed since then, longer than any reader caches readiness
/// (<see cref="Aggregates.AggregateReadiness.CacheFor"/>), does a run clear the aggregates; then it ends the reset.
/// Run it until it reports finished, then run both rebuild jobs until they do.
/// </summary>
public sealed record ResetAggregates : IRequest<QxResult<JobRun>>;
