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
/// <c>publishing</c>, <c>t</c> when it was set, <c>i</c> the pause's ID): present while publishing is paused. Clearing deletes the rows of the
/// <c>Aggregates</c> table page by page, each page's rows in one transaction per partition (at most 100 actions each).
/// The rebuild lease is the row <c>rebuild-lease</c> in the same partition (<c>o</c> its holder, <c>x</c> its expiry), taken and
/// renewed with an ETag condition.
/// </summary>
public sealed class AzureMaintenanceStore(StorageTables tables, TimeProvider? timeProvider = null) : IMaintenanceStore
{
    private const string Partition = "maintenance";
    private const string PublishingRow = "publishing";
    private const string LeaseRow = "rebuild-lease";
    private const int MaxLeaseAttempts = 3;
    private const int MaxActions = 100;

    // Every row: partition keys are never empty.
    private static readonly string EveryRow = TableClient.CreateQueryFilter($"PartitionKey gt {string.Empty}");

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<bool> IsPublishingPausedAsync(CancellationToken cancellationToken) =>
        await _tables.Jobs.GetAsync(Partition, PublishingRow, cancellationToken) is not null;

    // A pause set by a build that gave pauses no ID is known by its row's ETag, which a pause set later never has.
    public async Task<string?> GetPublishingPauseAsync(CancellationToken cancellationToken) =>
        await _tables.Jobs.GetAsync(Partition, PublishingRow, cancellationToken) is { } row ? row.GetString("i") ?? row.ETag.ToString() : null;

    public async Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        if (paused)
        {
            // Inserted only: a pause that is already set keeps its ID.
            await _tables.Jobs.SaveAsync(
                new TableEntity(Partition, PublishingRow) { ["t"] = Values.Ticks(_time.GetUtcNow()), ["i"] = Guid.NewGuid().ToString("N") }, null, cancellationToken);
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

    public async Task<bool> TryHoldRebuildLeaseAsync(string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        for (int attempt = 0; attempt < MaxLeaseAttempts; attempt++)
        {
            TableEntity? held = await _tables.Jobs.GetAsync(Partition, LeaseRow, cancellationToken);
            if (held is not null && held.GetString("o") != owner && Values.OptionalTime(held, "x") > now)
            {
                return false;
            }

            // Conditional on the lease as read (absent, expired, or this owner's), so of two executions racing for it,
            // one wins and the other reads it again.
            TableEntity lease = new(Partition, LeaseRow) { ["o"] = owner, ["x"] = Values.Ticks(now + duration) };
            ConditionalWriteResult written = await _tables.Jobs.SaveAsync(lease, held?.Token(), cancellationToken);
            if (written.Status == ConditionalWriteStatus.Updated)
            {
                return true;
            }
        }

        return false;
    }

    public async Task ReleaseRebuildLeaseAsync(string owner, CancellationToken cancellationToken)
    {
        if (await _tables.Jobs.GetAsync(Partition, LeaseRow, cancellationToken) is { } held && held.GetString("o") == owner)
        {
            await _tables.Jobs.DeleteIfUnchangedAsync(held, cancellationToken);
        }
    }
}
