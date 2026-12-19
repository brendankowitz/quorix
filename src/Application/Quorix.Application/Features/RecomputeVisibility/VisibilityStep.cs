// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.RecomputeVisibility;

/// <summary>What one visibility step did, for the worker's log. Counts only; nothing agent-written.</summary>
/// <param name="Examined">Agents fanned out, theses hidden or restored, or learnings refreshed by this step.</param>
/// <param name="Queued">Follow-up steps queued, the continuation included.</param>
/// <param name="Settled">True when the step finished its walk and settled the walk's outbox obligation.</param>
public sealed record VisibilityStep(int Examined, int Queued, bool Settled);
