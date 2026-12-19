// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scheduled job: queues the visibility walk again for every subject still marked in the outbox
/// <see cref="SweepVisibilityOutboxHandler.Grace"/> after its mark, at most
/// <see cref="SweepVisibilityOutboxHandler.MaxPerRun"/> a run. Catches the walks a crash between a ban (or its
/// overturn) and its queue message left unqueued, and walks whose messages were poisoned.
/// </summary>
public sealed record SweepVisibilityOutbox : IRequest<QxResult<JobRun>>;
