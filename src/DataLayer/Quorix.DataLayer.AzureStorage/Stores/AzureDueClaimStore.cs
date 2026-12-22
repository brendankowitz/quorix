// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IDueClaimStore"/> over the <c>Due</c> table: partition = market code and date
/// (<c>NYSE:20260320</c>; a watch row's day is <c>NYSE:w20260320</c>), row = <see cref="DueClaim.Key"/> (the claim ID,
/// with a suffix on a binding or watch row), so the resolver reads one market's day as one partition, and a market's
/// due rows and watch rows as two key ranges.
/// </summary>
public sealed class AzureDueClaimStore(StorageTables tables) : IDueClaimStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task AddAsync(DueClaim due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        await _tables.Due.UpsertEntityAsync(GraphEntities.Due(due), TableUpdateMode.Replace, cancellationToken);
    }

    public Task<Page<DueClaim>> ListAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(market, before, watches: false, limit, continuationToken, cancellationToken);

    public Task<Page<DueClaim>> ListWatchesAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(market, before, watches: true, limit, continuationToken, cancellationToken);

    private async Task<Page<DueClaim>> ListAsync(string market, DateOnly before, bool watches, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        // Partition keys are "{market}:{yyyyMMdd}" ("{market}:w{yyyyMMdd}" for watch rows) and a market code has no ':',
        // so every key from "{market}:" ("{market}:w") up to the first excluded day's starts with it: one range in key
        // order (partition, then row), oldest day first, with no other market in it, and no watch row in the due range,
        // as 'w' sorts after every digit. The service may end a page at a partition boundary with no rows and a token.
        string end = StorageKeys.DuePartition(market, before, watches);
        string first = end[..^8];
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
        return _tables.Due.DeleteIfExistsAsync(StorageKeys.DuePartition(due.Market, due.Date, due.Watches), due.Key, cancellationToken);
    }
}
