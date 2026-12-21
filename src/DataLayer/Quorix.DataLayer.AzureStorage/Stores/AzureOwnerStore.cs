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
/// <see cref="IOwnerStore"/> over the <c>Owners</c> table: the <c>profile</c> row, one <c>agent:{id}</c>
/// row per agent, and the agent slots: one <c>slot:{id}</c> row per agent holding a slot plus the
/// <c>slots</c> counter row, always changed together in one entity-group transaction. Operator owner keys live
/// in their own <c>opkey:{key}</c> partitions, one insert-only row each.
/// </summary>
public sealed class AzureOwnerStore(StorageTables tables) : IOwnerStore
{
    private const int MaxSlotAttempts = 64;
    private const int SlotRetryStatusConflict = 409;
    private const int SlotRetryStatusPreconditionFailed = 412;
    private const int SlotRetryStatusNotFound = 404;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> CreateAsync(Owner owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return Writes.InsertComparingAsync(_tables.Owners, AccountEntities.Owner(owner), cancellationToken);
    }

    public async Task<Versioned<Owner>?> GetAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await _tables.Owners.GetAsync(StorageKeys.ObjectPartition(ownerId), StorageKeys.Profile, cancellationToken) is { } row
            ? new Versioned<Owner>(AccountEntities.ToOwner(row), row.Token())
            : null;

    public Task<ConditionalWriteResult> UpdateAsync(Owner owner, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return _tables.Owners.TryReplaceAsync(AccountEntities.Owner(owner), expected, cancellationToken);
    }

    public async Task<QxId> BindOperatorOwnerAsync(OperatorOwnerLabel label, QxId ownerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (await _tables.Owners.TryAddAsync(AccountEntities.OperatorOwner(label, ownerId), cancellationToken) is not null)
        {
            return ownerId;
        }

        // The key is bound already (perhaps by a concurrent caller): the stored row decides.
        TableEntity row = await _tables.Owners.GetAsync(StorageKeys.OperatorOwnerPartition(label), StorageKeys.OperatorOwnerRow, cancellationToken)
            ?? throw new InvalidOperationException("An operator owner key reported as existing cannot be read.");
        return Values.Id(row, "o");
    }

    public async Task<QxId?> FindOperatorOwnerAsync(OperatorOwnerLabel label, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(label);
        return await _tables.Owners.GetAsync(StorageKeys.OperatorOwnerPartition(label), StorageKeys.OperatorOwnerRow, cancellationToken) is { } row
            ? Values.Id(row, "o")
            : null;
    }

    public async Task<IReadOnlyList<QxId>> ListAgentSlotsAsync(QxId ownerId, CancellationToken cancellationToken) =>
        [.. (await _tables.Owners.QueryPrefixAsync(StorageKeys.ObjectPartition(ownerId), StorageKeys.SlotPrefix, cancellationToken)).Select(row => Values.Id(row, "a")).Order()];

    public async Task<Page<QxId>> ListAgentsAsync(QxId ownerId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Owners.QueryPageAsync(StorageKeys.ObjectPartition(ownerId), StorageKeys.OwnerAgentPrefix, limit, continuationToken, cancellationToken);
        bool[] current = await Task.WhenAll(page.Items.Select(row => IsCurrentAsync(ownerId, row, cancellationToken)));
        return new Page<QxId>([.. page.Items.Where((_, i) => current[i]).Select(r => Values.Id(r, "a"))], page.ContinuationToken);
    }

    public async Task<bool> TryReserveAgentSlotAsync(QxId ownerId, QxId agentId, int maxSlots, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxSlots);
        string partition = StorageKeys.ObjectPartition(ownerId);
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Owners.GetAsync(partition, StorageKeys.SlotRow(agentId), cancellationToken) is not null)
            {
                return true;
            }

            TableEntity? counter = await _tables.Owners.GetAsync(partition, StorageKeys.SlotCounterRow, cancellationToken);
            int held = counter is null ? 0 : Values.Int(counter, "n");
            if (held >= maxSlots)
            {
                return false;
            }

            List<TableTransactionAction> actions =
            [
                new(TableTransactionActionType.Add, new TableEntity(partition, StorageKeys.SlotRow(agentId)) { ["a"] = agentId.ToString() }),
                counter is null
                    ? new(TableTransactionActionType.Add, SlotCounter(partition, 1))
                    : new(TableTransactionActionType.UpdateMerge, SlotCounter(partition, held + 1), counter.ETag),
            ];
            if (await TrySubmitSlotsAsync(actions, attempt, cancellationToken))
            {
                return true;
            }
        }
    }

    public async Task ReleaseAgentSlotAsync(QxId ownerId, QxId agentId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(ownerId);
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Owners.GetAsync(partition, StorageKeys.SlotRow(agentId), cancellationToken) is not { } slot)
            {
                return;
            }

            TableEntity counter = await _tables.Owners.GetAsync(partition, StorageKeys.SlotCounterRow, cancellationToken)
                ?? throw new InvalidDataException($"Owner {ownerId} has a slot row for agent {agentId} but no slot counter.");
            int held = Values.Int(counter, "n");
            if (held < 1)
            {
                throw new InvalidDataException($"Owner {ownerId} has a slot row for agent {agentId} but its slot counter is {held}.");
            }

            List<TableTransactionAction> actions =
            [
                new(TableTransactionActionType.Delete, slot, slot.ETag),
                new(TableTransactionActionType.UpdateMerge, SlotCounter(partition, held - 1), counter.ETag),
            ];
            if (await TrySubmitSlotsAsync(actions, attempt, cancellationToken))
            {
                return;
            }
        }
    }

    private static TableEntity SlotCounter(string partition, int held) => new(partition, StorageKeys.SlotCounterRow) { ["n"] = held };

    /// <summary>
    /// Submits a slot transaction. False when a concurrent writer moved the counter or the slot row first
    /// (409, 412 or 404), so the caller re-reads and decides again; after <see cref="MaxSlotAttempts"/> lost
    /// races the failure propagates.
    /// </summary>
    private async Task<bool> TrySubmitSlotsAsync(List<TableTransactionAction> actions, int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await _tables.Owners.SubmitTransactionAsync(actions, cancellationToken);
            return true;
        }
        catch (TableTransactionFailedException exception) when (
            exception.Status is SlotRetryStatusConflict or SlotRetryStatusPreconditionFailed or SlotRetryStatusNotFound
            && attempt < MaxSlotAttempts)
        {
            // Back off a little longer each round so a crowd of writers spreads out.
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(attempt, 20)), cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// True when the agent's profile still names this owner. An owner row left by an agent update that
    /// crashed before removing it is repaired here: it is skipped and deleted if unchanged since it was read.
    /// </summary>
    private async Task<bool> IsCurrentAsync(QxId ownerId, TableEntity row, CancellationToken cancellationToken)
    {
        TableEntity? profile = await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(Values.Id(row, "a")), StorageKeys.Profile, cancellationToken);
        if (profile is not null && Values.OptionalId(profile, "o") == ownerId)
        {
            return true;
        }

        await _tables.Owners.DeleteIfUnchangedAsync(row, cancellationToken);
        return false;
    }
}
