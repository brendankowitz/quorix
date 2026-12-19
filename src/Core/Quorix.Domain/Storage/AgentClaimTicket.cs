// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The one-time claim an owner redeems to take responsibility for a newly registered agent. Only the
/// SHA-256 of the claim token is stored; the token itself travels once, in the claim URL (INV-20).
/// </summary>
/// <param name="AgentId">The agent to claim.</param>
/// <param name="TokenHash">SHA-256 of the claim token.</param>
/// <param name="IssuedAt">When the agent registered.</param>
/// <param name="ExpiresAt">After this the claim can no longer be redeemed.</param>
public sealed record AgentClaimTicket(QxId AgentId, ContentHash TokenHash, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);
