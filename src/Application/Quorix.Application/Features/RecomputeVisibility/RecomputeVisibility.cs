// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RecomputeVisibility;

/// <summary>
/// Run by the visibility worker for each message on the visibility queue: one bounded step of the walk that
/// a ban or its overturn owes (<see cref="VisibilityWork"/>). Idempotent: running a step again hides, restores
/// and refreshes the same things, and queues its follow-up steps again.
/// </summary>
/// <param name="Work">The step.</param>
public sealed record RecomputeVisibility(VisibilityWork Work) : IRequest<QxResult<VisibilityStep>>;
