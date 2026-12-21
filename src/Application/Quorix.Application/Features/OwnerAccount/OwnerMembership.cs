// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>What an owner holds (<see cref="OwnerAgents.ReadMembershipAsync"/>).</summary>
/// <param name="Held">The agents whose profile names the owner, in ID order.</param>
/// <param name="Unresolved">Agents that hold one of the owner's slots but are not bound to it: a claim that stopped part way and may still complete.</param>
public sealed record OwnerMembership(IReadOnlyList<Agent> Held, IReadOnlyList<QxId> Unresolved);
