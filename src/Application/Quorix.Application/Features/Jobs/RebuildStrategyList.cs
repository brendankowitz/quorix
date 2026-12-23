// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: inserts any row missing from <c>StrategyList</c>. Safe while publishing continues, because it only
/// inserts absent rows. Start it after the first deploy, and again until it finishes: strategies published before the
/// list existed are absent until then.
/// </summary>
public sealed record RebuildStrategyList : IRequest<QxResult<JobRun>>;
