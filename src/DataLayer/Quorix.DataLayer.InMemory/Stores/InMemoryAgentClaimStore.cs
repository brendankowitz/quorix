// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IAgentClaimStore"/>: one ticket and at most one redemption per agent.</summary>
public sealed class InMemoryAgentClaimStore(InMemoryDatabase database) : IAgentClaimStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> CreateAsync(AgentClaimTicket ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        lock (_db.Gate)
        {
            if (_db.ClaimTickets.TryGetValue(ticket.AgentId, out AgentClaimTicket? stored))
            {
                return Task.FromResult(stored == ticket ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.ClaimTickets[ticket.AgentId] = ticket;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<AgentClaimTicket?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.ClaimTickets.GetValueOrDefault(agentId));
        }
    }

    public Task<ClaimRedemption> TryRedeemAsync(QxId agentId, AgentClaimRedemption redemption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(redemption);
        lock (_db.Gate)
        {
            if (!_db.ClaimTickets.TryGetValue(agentId, out AgentClaimTicket? ticket))
            {
                return Task.FromResult(ClaimRedemption.NoTicket);
            }

            if (_db.ClaimRedemptions.TryGetValue(agentId, out AgentClaimRedemption? stored))
            {
                return Task.FromResult(stored.OwnerId == redemption.OwnerId ? ClaimRedemption.AlreadyMine : ClaimRedemption.Other);
            }

            if (redemption.RedeemedAt >= ticket.ExpiresAt)
            {
                return Task.FromResult(ClaimRedemption.Expired);
            }

            _db.ClaimRedemptions[agentId] = redemption;
            return Task.FromResult(ClaimRedemption.Redeemed);
        }
    }

    public Task<AgentClaimRedemption?> GetRedemptionAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.ClaimRedemptions.GetValueOrDefault(agentId));
        }
    }
}
