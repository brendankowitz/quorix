// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: opens the moderation case of every reported node that has no open case and no decision made after
/// the report. Safe while reporting and moderation continue, because it only inserts absent rows. Start it after the
/// first deploy, and again until it finishes: reports filed before the queue existed, or accepted by a replica that
/// still ran the earlier build, are not in the queue until then.
/// </summary>
public sealed record RebuildReportCases : IRequest<QxResult<JobRun>>;
