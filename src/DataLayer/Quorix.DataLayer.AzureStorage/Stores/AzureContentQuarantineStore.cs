// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="IContentQuarantineStore"/> on <c>ByAgent</c> rows prefixed <c>cq:</c>.</summary>
public sealed class AzureContentQuarantineStore(StorageTables tables) : IContentQuarantineStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        TableEntity row = new(StorageKeys.ObjectPartition(entry.AgentId), StorageKeys.ContentQuarantineRow(entry.ActionId))
        {
            ["i"] = entry.ActionId.ToString(),
            ["s"] = entry.Subject.ToString(),
            ["t"] = Values.Ticks(entry.StartsAt),
        };
        return Writes.InsertComparingAsync(_tables.ByAgent, row, cancellationToken);
    }

    public async Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, QxId? before = null)
    {
        string partition = StorageKeys.ObjectPartition(agentId);

        // Reverse-time keys sort newest first. The action ID and the start time are read at two moments,
        // so the key range starts an hour before notBefore and the stored start time decides the window.
        // A cursor names the last action already shown, and older rows sort after that row key.
        string last = StorageKeys.ContentQuarantineRow(QxId.MinAt(notBefore.AddHours(-1)));
        string filter = before is { } cursor
            ? TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey gt {StorageKeys.ContentQuarantineRow(cursor)} and RowKey le {last}")
            : TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {StorageKeys.ContentQuarantinePrefix} and RowKey le {last}");
        Page<TableEntity> page = await _tables.ByAgent.QueryFilteredPageAsync(filter, $"{partition}\n{StorageKeys.ContentQuarantinePrefix}\n{notBefore.UtcTicks}\n{before}", limit, continuationToken, cancellationToken);
        return new Page<ContentQuarantinePointer>(
            [.. page.Items
                .Select(row => new ContentQuarantinePointer(agentId, Values.Id(row, "i"), Values.Node(row, "s"), Values.Time(row, "t")))
                .Where(pointer => pointer.StartsAt >= notBefore)],
            page.ContinuationToken);
    }
}
