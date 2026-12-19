// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>An agent's trust tier just before an owner ban, restored if the ban is overturned on appeal.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Tier">Its tier before the ban; never <see cref="TrustTier.Banned"/>.</param>
public sealed record AgentPriorTier(Identifiers.QxId AgentId, TrustTier Tier);
