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
/// subject with a reverse-time row key, newest first. The list row is rewritten on every replay.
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

    public async Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Enforcement.QueryPageAsync(StorageKeys.NodePartition(subject), null, limit, continuationToken, cancellationToken);
        return new Page<EnforcementAction>([.. page.Items.Where(r => r.RowKey != StorageKeys.Head).Select(GraphEntities.ToEnforcement)], page.ContinuationToken);
    }
}
