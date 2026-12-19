// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAgentClaimStore"/> over two rows in the agent's <c>Agents</c> partition: the ticket
/// (<c>claim</c>, insert-if-absent) and the redemption (<c>claim:redeemed</c>, insert-if-absent naming the
/// owner). The redemption row is what makes a redemption single-winner: a lost insert reads the row and
/// compares the owner. Redeemed tickets are kept for audit.
/// </summary>
public sealed class AzureAgentClaimStore(StorageTables tables) : IAgentClaimStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> CreateAsync(AgentClaimTicket ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return Writes.InsertComparingAsync(_tables.Agents, AccountEntities.ClaimTicket(ticket), cancellationToken);
    }

    public async Task<AgentClaimTicket?> GetAsync(QxId agentId, CancellationToken cancellationToken) =>
        await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.ClaimTicketRow, cancellationToken) is { } row
            ? AccountEntities.ToClaimTicket(row)
            : null;

    public async Task<ClaimRedemption> TryRedeemAsync(QxId agentId, AgentClaimRedemption redemption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(redemption);
        QxId ownerId = redemption.OwnerId;
        if (await GetAsync(agentId, cancellationToken) is not { } ticket)
        {
            return ClaimRedemption.NoTicket;
        }

        if (await RedeemerAsync(agentId, cancellationToken) is { } redeemer)
        {
            return redeemer == ownerId ? ClaimRedemption.AlreadyMine : ClaimRedemption.Other;
        }

        if (redemption.RedeemedAt >= ticket.ExpiresAt)
        {
            return ClaimRedemption.Expired;
        }

        if (await _tables.Agents.TryAddAsync(AccountEntities.ClaimRedemption(agentId, redemption), cancellationToken) is not null)
        {
            return ClaimRedemption.Redeemed;
        }

        // Another redemption landed between the read and the insert: the stored row decides.
        QxId winner = await RedeemerAsync(agentId, cancellationToken)
            ?? throw new InvalidOperationException($"The claim redemption of agent {agentId} reported as existing but cannot be read.");
        return winner == ownerId ? ClaimRedemption.AlreadyMine : ClaimRedemption.Other;
    }

    public async Task<AgentClaimRedemption?> GetRedemptionAsync(QxId agentId, CancellationToken cancellationToken) =>
        await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.ClaimRedemptionRow, cancellationToken) is { } row
            ? AccountEntities.ToClaimRedemption(row)
            : null;

    private async Task<QxId?> RedeemerAsync(QxId agentId, CancellationToken cancellationToken) =>
        (await GetRedemptionAsync(agentId, cancellationToken))?.OwnerId;
}
