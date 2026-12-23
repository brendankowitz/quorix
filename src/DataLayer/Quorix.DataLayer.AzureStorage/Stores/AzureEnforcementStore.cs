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
/// <see cref="IEnforcementStore"/> over the <c>Enforcement</c> table. Each action is first inserted under
/// its own reference (<c>ea_{id}</c>/<c>head</c>), which makes it unique by ID; then it is listed under its
/// subject with a reverse-time row key, newest first. The list row is rewritten on every replay. A
/// successor is first reserved, whole, in the superseded action's partition (<c>ea_{id}</c>/<c>successor</c>)
/// with an insert that fails if the row exists, so one successor wins per action.
/// </summary>
public sealed class AzureEnforcementStore(StorageTables tables) : IEnforcementStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        TableEntity anchor = GraphEntities.Enforcement(action, StorageKeys.NodePartition(new NodeRef(NodeType.EnforcementAction, action.Id)), StorageKeys.Head);
        WriteOutcome outcome = await Writes.InsertComparingAsync(_tables.Enforcement, anchor, cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            TableEntity listed = GraphEntities.Enforcement(action, StorageKeys.NodePartition(action.Subject), StorageKeys.EnforcementRow(action.Id));
            await _tables.Enforcement.UpsertEntityAsync(listed, TableUpdateMode.Replace, cancellationToken);
        }

        return outcome;
    }

    public async Task<SuccessorAppend> AppendSuccessorAsync(EnforcementAction successor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(successor);
        QxId superseded = successor.Supersedes ?? throw new ArgumentException("A successor must supersede an action.", nameof(successor));
        string partition = StorageKeys.NodePartition(new NodeRef(NodeType.EnforcementAction, superseded));
        EnforcementAction winner = successor;
        if (await _tables.Enforcement.TryAddAsync(GraphEntities.Enforcement(successor, partition, StorageKeys.SuccessorRow), cancellationToken) is null)
        {
            TableEntity stored = await _tables.Enforcement.GetAsync(partition, StorageKeys.SuccessorRow, cancellationToken)
                ?? throw new InvalidOperationException($"The successor of enforcement action {superseded} was reported present but cannot be read.");
            winner = GraphEntities.ToEnforcement(stored);
        }

        return new SuccessorAppend(winner, await AppendAsync(winner, cancellationToken));
    }

    public async Task<Page<StoredEnforcementAction>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        string filter = TableClient.CreateQueryFilter($"RowKey eq {StorageKeys.Head}");
        Page<TableEntity> page = await _tables.Enforcement.QueryFilteredPageAsync(filter, "enforcement\nhead", limit, continuationToken, cancellationToken);
        return new Page<StoredEnforcementAction>([.. page.Items.Select(row => new StoredEnforcementAction(row.PartitionKey, ReadOrNull(row)))], page.ContinuationToken);

        static EnforcementAction? ReadOrNull(TableEntity row)
        {
            try
            {
                return GraphEntities.ToEnforcement(row);
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
            {
                return null;
            }
        }
    }

    public async Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Enforcement.QueryPageAsync(StorageKeys.NodePartition(subject), null, limit, continuationToken, cancellationToken);
        return new Page<EnforcementAction>([.. page.Items.Where(r => r.RowKey != StorageKeys.Head).Select(GraphEntities.ToEnforcement)], page.ContinuationToken);
    }
}
