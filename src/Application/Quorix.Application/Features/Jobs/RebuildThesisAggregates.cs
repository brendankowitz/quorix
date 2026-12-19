// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job, the rebuild path of the projections kept per thesis. One pass visits every stored thesis, across as
/// many runs as it takes (each does at most <see cref="RebuildThesisAggregatesHandler.MaxUnitsPerRun"/> units, a unit
/// being one version or one retrospective, and saves its position inside a thesis): it recounts the track-record
/// tallies of the thesis's agent and instrument from their contribution rows, once per pass each, so damaged totals
/// are repaired before anything is applied to them; applies every version's recorded verdicts (a contribution already
/// stored adds nothing); repairs each version's owed-retrospective index; writes the review-index entry of every
/// stored retrospective, dated at its publication; and reconciles the latest version (its listing, the author's
/// inclusion in the instrument's record, and its direction entry). Every step is idempotent.
/// <para>
/// When a pass completes it marks the track records, the direction summary and the retrospective indexes ready
/// (<see cref="Domain.Storage.IAggregateReadinessStore"/>); until then their readers keep their legacy paths. A pass
/// that finds the aggregates were dropped (its pass record is gone) starts again from the beginning.
/// </para>
/// </summary>
public sealed record RebuildThesisAggregates : IRequest<QxResult<JobRun>>;
