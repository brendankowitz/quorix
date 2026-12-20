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

    // Every row: partition keys are never empty.
    private static readonly string EveryRow = TableClient.CreateQueryFilter($"PartitionKey gt {string.Empty}");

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

    public async Task<AggregateClearing> ClearAggregatesAsync(int max, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);

        // One service page of the whole table. A scan across partitions may answer with an empty page that still
        // carries a token; the caller follows it, page by page. Deleting the rows of a page does not move the token,
        // which points past them.
        Domain.Storage.Page<TableEntity> page = await _tables.Aggregates.QueryFilteredPageAsync(EveryRow, "aggregates-clear", max, continuationToken, cancellationToken);
        foreach (IGrouping<string, TableEntity> partition in page.Items.GroupBy(r => r.PartitionKey, StringComparer.Ordinal))
        {
            foreach (TableEntity[] chunk in partition.Chunk(MaxActions))
            {
                // Unconditional: nothing else writes while publishing is paused. A transaction fails as a whole when one
                // of its rows is already gone, so its rows are then deleted one by one: the scan does not pass them again.
                if (!await _tables.Aggregates.TrySubmitAsync(
                        [.. chunk.Select(r => new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(r.PartitionKey, r.RowKey), ETag.All))],
                        cancellationToken))
                {
                    foreach (TableEntity row in chunk)
                    {
                        await _tables.Aggregates.DeleteIfExistsAsync(row.PartitionKey, row.RowKey, cancellationToken);
                    }
                }
            }
        }

        return new AggregateClearing(page.Items.Count, page.ContinuationToken);
    }
}
