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
/// <see cref="IAgentStore"/> over <c>Handles</c> (insert-if-absent uniqueness, with takeover of an expired provisional reservation whose holder was never claimed) and the <c>Agents</c>
/// <c>profile</c> row (ETag updates). The public keys live on the profile row, so a key rotation and a
/// tier change share one ETag. An agent with an owner also has an <c>agent:{id}</c> row in the owner's
/// <c>Owners</c> partition, written after the profile and on every replay.
/// </summary>
public sealed class AzureAgentStore(StorageTables tables) : IAgentStore
{
    private const int MaxHandleAttempts = 16;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    /// <summary>
    /// One <c>Handles</c> row per handle naming the agent and, while unconfirmed, its provisional expiry
    /// (<c>u</c>). A free handle is an insert; an expired provisional row is taken over with an If-Match
    /// replace. A lost race re-reads and decides again.
    /// </summary>
    public async Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, DateTimeOffset unclaimedUntil, DateTimeOffset now, CancellationToken cancellationToken)
    {
        TableEntity reservation = AccountEntities.Handle(handle, agentId, unclaimedUntil);
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Handles.TryAddAsync(reservation, cancellationToken) is not null)
            {
                return true;
            }

            if (await ReadHandleAsync(handle, cancellationToken) is not { } row)
            {
                ThrowIfExhausted(attempt, handle);
                continue; // Removed between the insert and the read: try the insert again.
            }

            if (Values.Id(row, "a") == agentId)
            {
                return true;
            }

            if (Values.OptionalTime(row, "u") is not { } expiry || expiry >= now)
            {
                return false; // Confirmed, or still within its provisional window.
            }

            if (await IsClaimedAsync(Values.Id(row, "a"), cancellationToken))
            {
                return false; // Claimed by an owner whose claim has not confirmed the handle yet.
            }

            ConditionalWriteResult takeover = await _tables.Handles.TryReplaceAsync(reservation, row.Token(), cancellationToken);
            if (takeover.Status == ConditionalWriteStatus.Updated)
            {
                return true;
            }

            ThrowIfExhausted(attempt, handle);
        }
    }

    /// <summary>Clears the provisional expiry with an If-Match replace; idempotent once confirmed.</summary>
    public async Task<bool> ConfirmHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (await ReadHandleAsync(handle, cancellationToken) is not { } row || Values.Id(row, "a") != agentId)
            {
                return false;
            }

            if (Values.OptionalTime(row, "u") is null)
            {
                return true;
            }

            ConditionalWriteResult result = await _tables.Handles.TryReplaceAsync(AccountEntities.Handle(handle, agentId, unclaimedUntil: null), row.Token(), cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return true;
            }

            ThrowIfExhausted(attempt, handle);
        }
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
        if (result.Status == ConditionalWriteStatus.Updated)
        {
            // Written on every update, not only on an owner change: the profile is replaced first, so a
            // failure here leaves the owner's list without the agent until the next update rewrites it.
            if (agent.OwnerId is { } ownerId)
            {
                await _tables.Owners.UpsertEntityAsync(AccountEntities.OwnerAgent(ownerId, agent.Id), TableUpdateMode.Replace, cancellationToken);
            }

            if (stored.Value.OwnerId is { } previousOwner && previousOwner != agent.OwnerId)
            {
                await _tables.Owners.DeleteIfExistsAsync(StorageKeys.ObjectPartition(previousOwner), StorageKeys.OwnerAgentRow(agent.Id), cancellationToken);
            }
        }

        return result;
    }

    public async Task<Page<ProvisionalHandle>> ListProvisionalHandlesAsync(DateTimeOffset expiredBefore, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        long ticks = Values.Ticks(expiredBefore);
        Page<TableEntity> page = await _tables.Handles.QueryFilteredPageAsync(
            TableClient.CreateQueryFilter($"u lt {ticks}"),
            $"provisional-handles\n{ticks}",
            limit,
            continuationToken,
            cancellationToken);
        return new Page<ProvisionalHandle>(
            [.. page.Items.Select(r => new ProvisionalHandle(Handle.Parse(r.RowKey), Values.Id(r, "a"), Values.OptionalTime(r, "u")!.Value, r.Token()))],
            page.ContinuationToken);
    }

    public async Task<Page<HandleHolder>> ListHandleHoldersAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Handles.QueryFilteredPageAsync(filter: null, "handle-holders", limit, continuationToken, cancellationToken);
        return new Page<HandleHolder>([.. page.Items.Select(Holder)], page.ContinuationToken);
    }

    public async Task<IReadOnlyList<HandleHolder>> ListClaimedHandlesAsync(string prefix, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        if (prefix.Length < StorageKeys.HandlePartitionLength)
        {
            throw new ArgumentException($"Give at least {StorageKeys.HandlePartitionLength} characters: handles are partitioned by them.", nameof(prefix));
        }

        // "~" sorts after every character of a handle.
        List<TableEntity> rows = await _tables.Handles.TakeRangeAsync(
            prefix[..StorageKeys.HandlePartitionLength], prefix, prefix + "~", IAgentStore.MaxHandleRows, cancellationToken, TablePaging.SearchPages);
        return [.. rows.Select(Holder).Where(h => !h.Provisional).Take(limit)];
    }

    public async Task<bool> ReleaseHandleAsync(ProvisionalHandle reservation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        try
        {
            // The SDK answers a delete of an absent entity with its 404 response instead of throwing.
            Azure.Response response = await _tables.Handles.DeleteEntityAsync(
                StorageKeys.HandlePartition(reservation.Handle),
                StorageKeys.HandleRow(reservation.Handle),
                new Azure.ETag(reservation.Version.Value),
                cancellationToken);
            return response.Status != 404;
        }
        catch (Azure.RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    private static HandleHolder Holder(TableEntity row) =>
        new(row.RowKey, row.TryGetValue("a", out object? value) && value is string text && QxId.TryParse(text, out QxId id) ? id : null, row.ContainsKey("u"));

    private async Task<QxId?> HandleHolderAsync(Handle handle, CancellationToken cancellationToken) =>
        await ReadHandleAsync(handle, cancellationToken) is { } row ? Values.Id(row, "a") : null;

    /// <summary>True when the agent's claim ticket was redeemed (its <c>claim:redeemed</c> row exists).</summary>
    private async Task<bool> IsClaimedAsync(QxId agentId, CancellationToken cancellationToken) =>
        await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.ClaimRedemptionRow, cancellationToken) is not null;

    private Task<TableEntity?> ReadHandleAsync(Handle handle, CancellationToken cancellationToken) =>
        _tables.Handles.GetAsync(StorageKeys.HandlePartition(handle), StorageKeys.HandleRow(handle), cancellationToken);

    /// <summary>Each lost race means another writer made progress; a bounded retry keeps a pathological loop from spinning forever.</summary>
    private static void ThrowIfExhausted(int attempt, Handle handle)
    {
        if (attempt >= MaxHandleAttempts)
        {
            throw new InvalidOperationException($"The reservation of handle {handle} kept losing concurrent races; retry the request.");
        }
    }
}
