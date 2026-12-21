// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>What an owner sees of itself.</summary>
/// <param name="Owner">The owner record.</param>
/// <param name="Agents">Its agents, oldest first.</param>
/// <param name="Sanctions">Every sanction recorded against the owner or one of its agents, newest first, so the owner can appeal by ID.</param>
public sealed record OwnerAccountView(Owner Owner, ImmutableArray<Agent> Agents, ImmutableArray<EnforcementAction> Sanctions);
