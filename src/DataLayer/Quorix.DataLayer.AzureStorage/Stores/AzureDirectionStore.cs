// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IDirectionStore"/> over the <c>Aggregates</c> table, one partition per instrument (<c>dir:{instrument}</c>):
/// a <c>t:{thesis}</c> entry per thesis, and for each entry that contributes (directional, shown, not killed) an index row
/// <c>o:{owner}:{side}:{inverted expiry}:{thesis}</c>, so an owner's latest-expiring thesis on a side is the first row of
/// one prefix. The entry and its index row change in one transaction, conditional on the entry read.
/// </summary>
public sealed class AzureDirectionStore(StorageTables tables) : IDirectionStore
{
    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<AggregateWrite> ApplyAsync(DirectionEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string partition = Partition(entry.Instrument);
        string rowKey = $"t:{entry.ThesisId}";
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? row = await _tables.Aggregates.GetAsync(partition, rowKey, cancellationToken);
            DirectionEntry? stored = row is null ? null : ToEntry(row, entry.Instrument);
            (DirectionEntry merged, AggregateWrite result) = stored is null ? (entry, AggregateWrite.Applied) : DirectionMerge.Merge(stored, entry);
            if (stored == merged)
            {
                return result;
            }

            TableEntity updated = ToRow(partition, rowKey, merged);
            List<TableTransactionAction> actions =
            [
                row is null
                    ? new TableTransactionAction(TableTransactionActionType.Add, updated)
                    : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, row.ETag),
            ];
            string? before = stored is { Contributes: true } ? IndexKey(stored) : null;
            string? after = merged.Contributes ? IndexKey(merged) : null;
            if (before is not null && before != after)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(partition, before), Azure.ETag.All));
            }

            if (after is not null && before != after)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.UpsertReplace, new TableEntity(partition, after) { ["x"] = Values.Ticks(merged.ExpiresAt) }));
            }

            if (await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken))
            {
                return result;
            }

            if (attempt >= MaxAttempts)
            {
                throw new InvalidOperationException($"The direction entry of thesis {entry.ThesisId} kept changing; it is reconciled again by the next walk or rebuild.");
            }
        }
    }

    public async Task<OwnerDirections> GetOwnerAsync(InstrumentRef instrument, QxId ownerId, CancellationToken cancellationToken)
    {
        string partition = Partition(instrument);
        Task<Page<TableEntity>> bull = _tables.Aggregates.QueryPageAsync(partition, SidePrefix(ownerId, MarketSide.Bull), 1, null, cancellationToken);
        Task<Page<TableEntity>> bear = _tables.Aggregates.QueryPageAsync(partition, SidePrefix(ownerId, MarketSide.Bear), 1, null, cancellationToken);
        return new OwnerDirections(Latest(await bull), Latest(await bear));
    }

    private static DateTimeOffset? Latest(Page<TableEntity> page) => page.Items.Count == 0 ? null : Values.Time(page.Items[0], "x");

    private static string Partition(InstrumentRef instrument) => $"dir:{StorageKeys.InstrumentPartition(instrument)}";

    private static string SidePrefix(QxId ownerId, MarketSide side) => string.Create(CultureInfo.InvariantCulture, $"o:{ownerId}:{(int)side}:");

    // Latest expiry first: the ticks inverted, zero-padded.
    private static string IndexKey(DirectionEntry entry) =>
        string.Create(CultureInfo.InvariantCulture, $"{SidePrefix(entry.OwnerId, entry.Side)}{DateTimeOffset.MaxValue.UtcTicks - entry.ExpiresAt.UtcTicks:D19}:{entry.ThesisId}");

    private static TableEntity ToRow(string partition, string rowKey, DirectionEntry entry) => new(partition, rowKey)
    {
        ["i"] = entry.ThesisId.ToString(),
        ["v"] = entry.Version,
        ["o"] = entry.OwnerId.ToString(),
        ["s"] = (int)entry.Side,
        ["x"] = Values.Ticks(entry.ExpiresAt),
        ["k"] = entry.Killed,
        ["h"] = entry.Hidden,
        ["g"] = entry.Generation,
    };

    private static DirectionEntry ToEntry(TableEntity row, InstrumentRef instrument) => new(
        instrument,
        Values.Id(row, "i"),
        row.GetInt32("v") ?? 0,
        Values.Id(row, "o"),
        (MarketSide)(row.GetInt32("s") ?? 0),
        Values.Time(row, "x"),
        row.GetBoolean("k") == true,
        row.GetBoolean("h") == true,
        row.GetInt64("g") ?? 0);
}
