// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IVisibilityOutbox"/> in the <c>Jobs</c> table: partition <c>visibility</c>, one row per subject
/// (its node reference) holding when it was marked (<c>t</c>). Entries live only until their recompute finishes,
/// and bans are rare, so the partition stays small and the sweeper reads it whole. Partition
/// <c>visibility-subject</c> keeps one empty row per subject ever marked, for the rebuild.
/// </summary>
public sealed class AzureVisibilityOutbox(StorageTables tables) : IVisibilityOutbox
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<VersionToken> MarkAsync(NodeRef subject, DateTimeOffset at, CancellationToken cancellationToken)
    {
        Check(subject);
        await _tables.Jobs.UpsertEntityAsync(new TableEntity(StorageKeys.VisibilitySubjectPartition, StorageKeys.NodePartition(subject)), TableUpdateMode.Replace, cancellationToken);
        TableEntity row = new(StorageKeys.VisibilityOutboxPartition, StorageKeys.NodePartition(subject)) { ["t"] = Values.Ticks(at) };
        Azure.Response response = await _tables.Jobs.UpsertEntityAsync(row, TableUpdateMode.Replace, cancellationToken);
        return response.Headers.ETag is { } etag ? new VersionToken(etag.ToString()) : throw new InvalidOperationException("The table service returned no ETag.");
    }

    public async Task<PendingVisibility?> GetAsync(NodeRef subject, CancellationToken cancellationToken) =>
        await _tables.Jobs.GetAsync(StorageKeys.VisibilityOutboxPartition, StorageKeys.NodePartition(subject), cancellationToken) is { } row
            ? ToPending(row)
            : null;

    public async Task<bool> CompleteAsync(NodeRef subject, VersionToken expected, CancellationToken cancellationToken)
    {
        try
        {
            // The SDK answers a delete of an absent entity with its 404 response instead of throwing.
            Azure.Response response = await _tables.Jobs.DeleteEntityAsync(StorageKeys.VisibilityOutboxPartition, StorageKeys.NodePartition(subject), new Azure.ETag(expected.Value), cancellationToken);
            return response.Status != 404;
        }
        catch (Azure.RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<PendingVisibility>> ListAsync(DateTimeOffset markedBefore, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        long ticks = Values.Ticks(markedBefore);
        List<PendingVisibility> pending = [];
        await foreach (TableEntity row in _tables.Jobs.QueryAsync<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {StorageKeys.VisibilityOutboxPartition} and t le {ticks}"),
            cancellationToken: cancellationToken))
        {
            pending.Add(ToPending(row));
        }

        // Read whole (the partition holds only unfinished recomputes) so the oldest come first.
        return [.. pending.OrderBy(p => p.Since).ThenBy(p => p.Subject.ToString(), StringComparer.Ordinal).Take(limit)];
    }

    public async Task<Page<NodeRef>> ListSubjectsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Jobs.QueryPageAsync(StorageKeys.VisibilitySubjectPartition, null, limit, continuationToken, cancellationToken);
        return new Page<NodeRef>([.. page.Items.Select(row => NodeRef.Parse(row.RowKey))], page.ContinuationToken);
    }

    private static PendingVisibility ToPending(TableEntity row) =>
        new(NodeRef.Parse(row.RowKey), Values.Time(row, "t"), row.Token());

    private static void Check(NodeRef subject)
    {
        if (subject.Type is not (NodeType.Agent or NodeType.Owner))
        {
            throw new ArgumentException("Visibility is recomputed for agents and owners only.", nameof(subject));
        }
    }
}
