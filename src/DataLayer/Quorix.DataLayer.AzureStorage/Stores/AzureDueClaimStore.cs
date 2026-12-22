// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IDueClaimStore"/> over the <c>Due</c> table: partition = market code and date
/// (<c>NYSE:20260320</c>), row = <see cref="DueClaim.Key"/> (the claim ID, with a suffix on a binding row), so the
/// resolver reads one market's day as one partition.
/// </summary>
public sealed class AzureDueClaimStore(StorageTables tables) : IDueClaimStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task AddAsync(DueClaim due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        await _tables.Due.UpsertEntityAsync(GraphEntities.Due(due), TableUpdateMode.Replace, cancellationToken);
    }

    public async Task<Page<DueClaim>> ListAsync(string market, DateOnly day, DateTimeOffset dueBy, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.DuePartition(market, day);
        Page<TableEntity> page = DueClaim.DayEnded(day, dueBy)
            ? await _tables.Due.QueryPageAsync(partition, null, limit, continuationToken, cancellationToken)
            // A day not over yet: only rows whose deadline has passed, filtered by the service. A row without one
            // has no "by" property and is not matched; it is listed once its day has ended.
            : await _tables.Due.QueryFilteredPageAsync(
                TableClient.CreateQueryFilter($"PartitionKey eq {partition} and by le {dueBy.UtcTicks}"),
                $"{partition}\nby<={dueBy.UtcTicks}",
                limit,
                continuationToken,
                cancellationToken);
        return new Page<DueClaim>([.. page.Items.Select(GraphEntities.ToDue)], page.ContinuationToken);
    }

    public Task RemoveAsync(DueClaim due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        return _tables.Due.DeleteIfExistsAsync(StorageKeys.DuePartition(due.Market, due.Date), due.Key, cancellationToken);
    }
}
