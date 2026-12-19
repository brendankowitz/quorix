// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job, the rebuild path of the projections kept per thesis: for every stored thesis, at most
/// <see cref="RebuildThesisAggregatesHandler.MaxPerRun"/> a run and resuming where the last run stopped, it applies
/// every recorded verdict to the track-record tallies (<see cref="Domain.Storage.ITrackRecordStore"/>: a contribution
/// already stored adds nothing), recounts the tallies of the agents and instruments each page touched from their
/// contribution rows, reconciles the
/// latest version (its listing, the author's inclusion in the instrument's record, and its direction entry,
/// <see cref="Domain.Storage.IDirectionStore"/>), and repairs each version's owed-retrospective index. Every step is
/// idempotent, so a run with nothing wrong changes nothing, and a run after lost updates (or over data written before
/// the projections existed) brings them in line. Once it reports finished, the next run starts over.
/// </summary>
public sealed record RebuildThesisAggregates : IRequest<QxResult<JobRun>>;
