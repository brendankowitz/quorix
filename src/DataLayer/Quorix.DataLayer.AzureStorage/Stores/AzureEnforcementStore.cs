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
/// subject with a reverse-time row key, newest first. A replay adds a missing list row and repairs one that
/// differs, but never moves the time it was first listed (<see cref="ToRecorded"/>). A successor is first reserved, whole, in the superseded
/// action's partition (<c>ea_{id}</c>/<c>successor</c>) with an insert that fails if the row exists, so one successor wins per action.
/// </summary>
public sealed class AzureEnforcementStore(StorageTables tables) : IEnforcementStore
{
    // On a row whose service Timestamp is that of its first insert, until a repair moves that time to "lt".
    private const string InsertedOnce = "io";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        TableEntity anchor = GraphEntities.Enforcement(action, StorageKeys.NodePartition(new NodeRef(NodeType.EnforcementAction, action.Id)), StorageKeys.Head);
        WriteOutcome outcome = await Writes.InsertComparingAsync(_tables.Enforcement, anchor, cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            TableEntity listed = GraphEntities.Enforcement(action, StorageKeys.NodePartition(action.Subject), StorageKeys.EnforcementRow(action.Id));
            await ListOnceAsync(listed, cancellationToken);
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
        // Not through ListRecordedAsync: only the ledger needs the recorded time, so a damaged one must not fail a check of standing.
        Page<TableEntity> page = await _tables.Enforcement.QueryPageAsync(StorageKeys.NodePartition(subject), null, limit, continuationToken, cancellationToken);
        return new Page<EnforcementAction>([.. page.Items.Where(r => r.RowKey != StorageKeys.Head).Select(GraphEntities.ToEnforcement)], page.ContinuationToken);
    }

    public async Task<Page<RecordedEnforcementAction>> ListRecordedAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Enforcement.QueryPageAsync(StorageKeys.NodePartition(subject), null, limit, continuationToken, cancellationToken);
        return new Page<RecordedEnforcementAction>(
            [.. page.Items.Where(r => r.RowKey != StorageKeys.Head).Select(ToRecorded)],
            page.ContinuationToken);
    }

    public async Task<RecordedEnforcementAction?> GetRecordedAsync(NodeRef subject, QxId actionId, CancellationToken cancellationToken) =>
        await _tables.Enforcement.GetAsync(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(actionId), cancellationToken) is { } row ? ToRecorded(row) : null;

    public async Task<EnforcementAction?> GetSuccessorAsync(QxId actionId, CancellationToken cancellationToken) =>
        await _tables.Enforcement.GetAsync(StorageKeys.NodePartition(new NodeRef(NodeType.EnforcementAction, actionId)), StorageKeys.SuccessorRow, cancellationToken) is { } row
            ? GraphEntities.ToEnforcement(row)
            : null;

    // The service dates the insert itself, so a call that runs past the end of a week cannot date its row before it. A row
    // with neither property was written by an earlier build, which replaced rows on every replay: its service time tells
    // nothing, so it counts from when it was decided: an original's start (its ID can be minted after it), a successor's ID (it keeps the original's start).
    private static RecordedEnforcementAction ToRecorded(TableEntity row)
    {
        EnforcementAction action = GraphEntities.ToEnforcement(row);
        DateTimeOffset decided = action.Supersedes is null ? action.StartsAt : action.Id.Timestamp;
        return new RecordedEnforcementAction(action, row.ContainsKey("lt") || row.ContainsKey(InsertedOnce) ? Values.ListedAt(row) : decided);
    }

    private async Task ListOnceAsync(TableEntity listed, CancellationToken cancellationToken)
    {
        listed[InsertedOnce] = true;
        if (await _tables.Enforcement.TryAddAsync(listed, cancellationToken) is not null)
        {
            return;
        }

        TableEntity stored = await _tables.Enforcement.GetAsync(listed.PartitionKey, listed.RowKey, cancellationToken)
            ?? throw new InvalidOperationException($"{listed.PartitionKey}/{listed.RowKey} reported as existing but cannot be read.");
        listed.Remove(InsertedOnce);
        foreach (string property in new[] { "lt", InsertedOnce })
        {
            if (stored.TryGetValue(property, out object? kept))
            {
                listed[property] = kept;
            }
        }

        if (!TableOperations.SameContent(stored, listed))
        {
            if (listed.Remove(InsertedOnce))
            {
                listed["lt"] = Values.Ticks(Values.ListedAt(stored));
            }

            await _tables.Enforcement.UpsertEntityAsync(listed, TableUpdateMode.Replace, cancellationToken);
        }
    }
}
