// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job, the rebuild path of the learning evidence tallies (<see cref="Domain.Storage.ILearningEvidenceStore"/>):
/// for every stored learning, at most <see cref="RebuildLearningAggregatesHandler.MaxPerRun"/> a run and resuming where
/// the last run stopped, it records the evidence decision of every retrospective linked to it (its derived-from and
/// contradicted-by links, and the retrospectives it was proposed from) under each contributor's standing now, then
/// refreshes the saved state of each context it touched and of the learning's own. Idempotent: a decision already
/// recorded at the same or a newer generation changes nothing. Once it reports finished, the next run starts over.
/// </summary>
public sealed record RebuildLearningAggregates : IRequest<QxResult<JobRun>>;
