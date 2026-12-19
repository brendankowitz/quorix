// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IUseOnceStore"/> in <c>UseOnce</c>. An agent's markers share the agent's partition; anonymous
/// markers (registration challenges) spread over 256 partitions <c>{kind:D2}-{first two hex}</c>. The row
/// is <c>{kind:D2}-{hash}</c> with <c>x</c> = expiry ticks. Insert-if-absent makes use exactly once.
/// </summary>
public sealed class AzureUseOnceStore(StorageTables tables) : IUseOnceStore
{
    /// <summary>The most expired markers one purge deletes, so the caller's request stays short.</summary>
    private const int PurgeBatch = 100;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> TryUseAsync(UseOnceKey key, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        TableEntity entity = new(Partition(key), Row(key)) { ["x"] = Values.Ticks(expiresAt) };
        return await _tables.UseOnce.TryAddAsync(entity, cancellationToken) is not null;
    }

    public async Task<int> PurgeExpiredAsync(UseOnceKey near, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(near);
        string partition = Partition(near);
        long ticks = Values.Ticks(now);
        int deleted = 0;
        await foreach (TableEntity row in _tables.UseOnce.QueryAsync<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {partition} and x le {ticks}"), maxPerPage: PurgeBatch, select: ["PartitionKey", "RowKey", "x"], cancellationToken: cancellationToken))
        {
            await _tables.UseOnce.DeleteIfUnchangedAsync(row, cancellationToken);
            if (++deleted >= PurgeBatch)
            {
                break;
            }
        }

        return deleted;
    }

    private static string Partition(UseOnceKey key) => key.Agent is { } agent
        ? StorageKeys.ObjectPartition(agent)
        : string.Create(CultureInfo.InvariantCulture, $"{(int)key.Kind:D2}-{key.Value.Value[..2]}");

    private static string Row(UseOnceKey key) => string.Create(CultureInfo.InvariantCulture, $"{(int)key.Kind:D2}-{key.Value.Value}");
}
