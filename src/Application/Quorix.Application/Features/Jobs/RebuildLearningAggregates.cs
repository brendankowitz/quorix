// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job, the rebuild path of the learning evidence tallies (<see cref="Domain.Storage.ILearningEvidenceStore"/>).
/// One pass visits every stored learning, across as many runs as it takes (each does at most
/// <see cref="RebuildLearningAggregatesHandler.MaxUnitsPerRun"/> units, a unit being one linked retrospective or one
/// context, and saves its position inside a learning): it records the evidence decision of every retrospective linked
/// to it (the retrospectives it was proposed from, and its derived-from and contradicted-by links) under each
/// contributor's standing now, then marks the learning's tallies complete and refreshes the saved state of every context
/// the learning has evidence in and of its own, keeping the adoption date a state already has. Marking first means a
/// link made while the contexts are listed refreshes its own context's state, so no context is left without one.
/// <para>
/// A retrospective linked both ways (a supporting and a contradicting edge, or a contradicting edge to one the learning
/// was proposed from) is an integrity conflict: it is not recorded, the integrity alert (event 3001) is raised, and the
/// learning is marked in doubt, its state left as it is, so it reads as unverified. A learning the pass fails on (event
/// 3024) is marked in doubt too, and so is one a link found conflicting while the pass ran: the pass does not replace
/// that doubt. When a pass completes with no learning failed it marks the learning evidence ready
/// (<see cref="Domain.Storage.IAggregateReadinessStore"/>); otherwise the next pass tries every learning again. A pass
/// ended by an aggregates reset starts again from the beginning. Idempotent.
/// </para>
/// </summary>
public sealed record RebuildLearningAggregates : IRequest<QxResult<JobRun>>;
