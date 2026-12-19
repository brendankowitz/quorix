// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Claim tickets for registered agents that no owner has claimed yet.</summary>
public interface IAgentClaimStore
{
    /// <summary>Inserts the agent's ticket if absent. <see cref="WriteOutcome.AlreadyExists"/> for the identical ticket, <see cref="WriteOutcome.Conflict"/> for a different one.</summary>
    Task<WriteOutcome> CreateAsync(AgentClaimTicket ticket, CancellationToken cancellationToken);

    /// <summary>The agent's ticket, or null when there is none.</summary>
    Task<AgentClaimTicket?> GetAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the ticket redeemed by <paramref name="ownerId"/>. Storage contract: one redemption row per
    /// agent naming the owner, written insert-if-absent; on an insert conflict the stored row is read and its
    /// owner compared. <see cref="ClaimRedemption.Redeemed"/> when this call redeemed it,
    /// <see cref="ClaimRedemption.AlreadyMine"/> when this owner redeemed it earlier (so a claim that stopped
    /// after redeeming can be retried to completion, even after the claim URL expired),
    /// <see cref="ClaimRedemption.Expired"/> when there is no redemption yet and <paramref name="redeemedAt"/>
    /// is at or after the ticket's expiry,
    /// <see cref="ClaimRedemption.Other"/> when another owner did, and <see cref="ClaimRedemption.NoTicket"/>
    /// when there is no ticket. Redeemed tickets stay for audit.
    /// </summary>
    Task<ClaimRedemption> TryRedeemAsync(QxId agentId, QxId ownerId, DateTimeOffset redeemedAt, CancellationToken cancellationToken);

    /// <summary>The owner who redeemed the agent's ticket, or null when it is not redeemed.</summary>
    Task<QxId?> GetRedeemerAsync(QxId agentId, CancellationToken cancellationToken);
}
