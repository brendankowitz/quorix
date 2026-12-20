// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IMaintenanceStore"/>. The pause is one row in the <c>Jobs</c> table (partition <c>maintenance</c>, row
/// <c>publishing</c>, <c>t</c> when it was set): present while publishing is paused. Clearing deletes the rows of the
/// <c>Aggregates</c> table page by page, each page's rows in one transaction per partition (at most 100 actions each).
/// </summary>
public sealed class AzureMaintenanceStore(StorageTables tables, TimeProvider? timeProvider = null) : IMaintenanceStore
{
    private const string Partition = "maintenance";
    private const string PublishingRow = "publishing";
    private const int MaxActions = 100;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<bool> IsPublishingPausedAsync(CancellationToken cancellationToken) =>
        await _tables.Jobs.GetAsync(Partition, PublishingRow, cancellationToken) is not null;

    public async Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        if (paused)
        {
            await _tables.Jobs.UpsertEntityAsync(
                new TableEntity(Partition, PublishingRow) { ["t"] = Values.Ticks(_time.GetUtcNow()) }, TableUpdateMode.Replace, cancellationToken);
        }
        else
        {
            await _tables.Jobs.DeleteIfExistsAsync(Partition, PublishingRow, cancellationToken);
        }
    }

    public async Task<int> ClearAggregatesAsync(int max, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);

        // The first non-empty page from the start of the table: a scan may answer with empty pages that still carry a
        // continuation, so those are followed rather than read as the end.
        List<TableEntity> rows = [];
        AsyncPageable<TableEntity> query = _tables.Aggregates.QueryAsync<TableEntity>(maxPerPage: max, select: ["PartitionKey", "RowKey"], cancellationToken: cancellationToken);
        await foreach (Azure.Page<TableEntity> page in query.AsPages(pageSizeHint: max))
        {
            if (page.Values.Count > 0)
            {
                rows.AddRange(page.Values);
                break;
            }
        }

        foreach (IGrouping<string, TableEntity> partition in rows.GroupBy(r => r.PartitionKey, StringComparer.Ordinal))
        {
            foreach (TableEntity[] chunk in partition.Chunk(MaxActions))
            {
                // Unconditional: nothing else writes while publishing is paused, and a row already gone only fails this
                // transaction, whose rows the next call reads again.
                await _tables.Aggregates.TrySubmitAsync(
                    [.. chunk.Select(r => new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(r.PartitionKey, r.RowKey), ETag.All))],
                    cancellationToken);
            }
        }

        return rows.Count;
    }
}
