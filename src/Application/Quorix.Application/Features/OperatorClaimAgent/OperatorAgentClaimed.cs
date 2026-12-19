// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.ClaimAgent;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.OperatorClaimAgent;

/// <summary>The agent now belongs to the operator-managed owner.</summary>
/// <param name="Claim">The claim, as the owner path reports it.</param>
/// <param name="OwnerId">The owner the label resolved to.</param>
/// <param name="OwnerCreated">True when this call created the owner record.</param>
public sealed record OperatorAgentClaimed(AgentClaimed Claim, QxId OwnerId, bool OwnerCreated);
