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

    public async Task<Page<DueClaim>> ListAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        // Partition keys are "{market}:{yyyyMMdd}" and a market code has no ':', so every key from "{market}:" up to the
        // first excluded day's starts with "{market}:": one range in key order (partition, then row), oldest day first,
        // with no other market in it. The service may end a page at a partition boundary with no rows and a token.
        string end = StorageKeys.DuePartition(market, before);
        string first = end[..(market.Length + 1)];
        Page<TableEntity> page = await _tables.Due.QueryFilteredPageAsync(
            TableClient.CreateQueryFilter($"PartitionKey ge {first} and PartitionKey lt {end}"),
            $"due\n{first}\n<{end}",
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
