// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeAgentClaimStore : IAgentClaimStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<QxId, AgentClaimTicket> _tickets = [];
    private readonly Dictionary<QxId, QxId> _redeemedBy = [];

    public IReadOnlyCollection<AgentClaimTicket> All { get { lock (_gate) { return [.. _tickets.Values]; } } }

    /// <summary>True when the agent's ticket was redeemed; the agent store reads it, as the real stores share the row.</summary>
    public bool IsRedeemed(QxId agentId)
    {
        lock (_gate)
        {
            return _redeemedBy.ContainsKey(agentId);
        }
    }

    public Task<WriteOutcome> CreateAsync(AgentClaimTicket ticket, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_tickets.TryGetValue(ticket.AgentId, out AgentClaimTicket? existing))
            {
                return Task.FromResult(existing == ticket ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _tickets[ticket.AgentId] = ticket;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<AgentClaimTicket?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_tickets.GetValueOrDefault(agentId));
        }
    }

    public Task<ClaimRedemption> TryRedeemAsync(QxId agentId, QxId ownerId, DateTimeOffset redeemedAt, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_tickets.TryGetValue(agentId, out AgentClaimTicket? ticket))
            {
                return Task.FromResult(ClaimRedemption.NoTicket);
            }

            if (_redeemedBy.TryGetValue(agentId, out QxId redeemer))
            {
                return Task.FromResult(redeemer == ownerId ? ClaimRedemption.AlreadyMine : ClaimRedemption.Other);
            }

            if (redeemedAt >= ticket.ExpiresAt)
            {
                return Task.FromResult(ClaimRedemption.Expired);
            }

            _redeemedBy[agentId] = ownerId;
            return Task.FromResult(ClaimRedemption.Redeemed);
        }
    }

    public Task<QxId?> GetRedeemerAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<QxId?>(_redeemedBy.TryGetValue(agentId, out QxId owner) ? owner : null);
        }
    }
}
