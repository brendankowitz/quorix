// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Whether a unit of quota was consumed, and the counts in the window afterwards.</summary>
/// <param name="Allowed">True when the unit was consumed from both the agent and the owner counter.</param>
/// <param name="RefusedBy">Which counter was full when not allowed; null when allowed.</param>
/// <param name="AgentUsed">Units the agent has used in the window.</param>
/// <param name="OwnerUsed">Units the owner's agents have used in the window; null when the owner is not capped for this kind.</param>
/// <param name="WindowEnd">When the window resets; the retry time for a refused call.</param>
public sealed record QuotaDecision(bool Allowed, QuotaSubject? RefusedBy, int AgentUsed, int? OwnerUsed, DateTimeOffset WindowEnd);
