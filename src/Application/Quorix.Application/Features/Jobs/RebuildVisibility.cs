// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job, the listing projection's rebuild path: marks an obligation with no cause and queues its visibility
/// walk for every subject a ban or an overturn was ever recorded against (<see cref="Domain.Storage.IVisibilityOutbox.ListSubjectsAsync"/>),
/// at most <see cref="RebuildVisibilityHandler.MaxPerRun"/> a run, resuming where the last run stopped. Each walk
/// brings the subject's listing entries and learning states in line with its standing now, so running it after
/// lost or damaged listing state repairs it, and running it with nothing wrong changes nothing.
/// </summary>
public sealed record RebuildVisibility : IRequest<QxResult<JobRun>>;
