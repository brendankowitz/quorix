// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAgentStore"/> over <c>Handles</c> (insert-if-absent uniqueness) and the <c>Agents</c>
/// <c>profile</c> row (ETag updates). The public keys live on the profile row, so a key rotation and a
/// tier change share one ETag. An agent with an owner also has an <c>agent:{id}</c> row in the owner's
/// <c>Owners</c> partition, written after the profile and on every replay.
/// </summary>
public sealed class AzureAgentStore(StorageTables tables) : IAgentStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken)
    {
        if (await _tables.Handles.TryAddAsync(AccountEntities.Handle(handle, agentId), cancellationToken) is not null)
        {
            return true;
        }

        return await HandleHolderAsync(handle, cancellationToken) == agentId;
    }

    public async Task<WriteOutcome> CreateAsync(Agent agent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        StorageLimits.CheckPublicKeys(agent);
        if (await HandleHolderAsync(agent.Handle, cancellationToken) != agent.Id)
        {
            throw new InvalidOperationException($"Reserve the handle {agent.Handle} for agent {agent.Id} before creating the agent.");
        }

        WriteOutcome outcome = await Writes.InsertComparingAsync(_tables.Agents, AccountEntities.Agent(agent), cancellationToken);
        if (outcome != WriteOutcome.Conflict && agent.OwnerId is { } ownerId)
        {
            await _tables.Owners.UpsertEntityAsync(AccountEntities.OwnerAgent(ownerId, agent.Id), TableUpdateMode.Replace, cancellationToken);
        }

        return outcome;
    }

    public async Task<Versioned<Agent>?> GetAsync(QxId agentId, CancellationToken cancellationToken) =>
        await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.Profile, cancellationToken) is { } row
            ? new Versioned<Agent>(AccountEntities.ToAgent(row), row.Token())
            : null;

    public async Task<Versioned<Agent>?> GetByHandleAsync(Handle handle, CancellationToken cancellationToken) =>
        await HandleHolderAsync(handle, cancellationToken) is { } agentId ? await GetAsync(agentId, cancellationToken) : null;

    public async Task<ConditionalWriteResult> UpdateAsync(Agent agent, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        StorageLimits.CheckPublicKeys(agent);
        Versioned<Agent>? stored = await GetAsync(agent.Id, cancellationToken);
        if (stored is null)
        {
            return ConditionalWriteResult.NotFound;
        }

        if (stored.Version != expected)
        {
            return ConditionalWriteResult.PreconditionFailed;
        }

        if (agent.Handle != stored.Value.Handle || agent.CreatedAt != stored.Value.CreatedAt)
        {
            throw new ArgumentException("An agent update changes only its tier, keys, model and owner; the handle and creation time are fixed.", nameof(agent));
        }

        ConditionalWriteResult result = await _tables.Agents.TryReplaceAsync(AccountEntities.Agent(agent), expected, cancellationToken);
        if (result.Status == ConditionalWriteStatus.Updated && agent.OwnerId != stored.Value.OwnerId)
        {
            if (agent.OwnerId is { } ownerId)
            {
                await _tables.Owners.UpsertEntityAsync(AccountEntities.OwnerAgent(ownerId, agent.Id), TableUpdateMode.Replace, cancellationToken);
            }

            if (stored.Value.OwnerId is { } previousOwner)
            {
                await _tables.Owners.DeleteIfExistsAsync(StorageKeys.ObjectPartition(previousOwner), StorageKeys.OwnerAgentRow(agent.Id), cancellationToken);
            }
        }

        return result;
    }

    private async Task<QxId?> HandleHolderAsync(Handle handle, CancellationToken cancellationToken) =>
        await _tables.Handles.GetAsync(StorageKeys.HandlePartition(handle), StorageKeys.HandleRow(handle), cancellationToken) is { } row
            ? Values.Id(row, "a")
            : null;
}
