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
/// a <c>t:{thesis}</c> entry per thesis (with its pending sides, if any, in <c>pd</c>: <c>version,owner,side,lapse ticks</c>
/// separated by <c>;</c>), and an index row <c>o:{owner}:{side}:{inverted expiry}:{thesis}</c> for its committed side while
/// it contributes (directional, shown, not killed) and one for each pending side (expiring when it lapses), so an owner's
/// latest-expiring thesis on a side is the first row of one prefix. The entry and its index rows change in one
/// transaction, conditional on the entry read.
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
            (DirectionEntry merged, AggregateWrite result) = DirectionMerge.Merge(stored, entry);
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
            Dictionary<string, DateTimeOffset> before = stored is null ? [] : IndexRows(stored);
            Dictionary<string, DateTimeOffset> after = IndexRows(merged);
            foreach (string gone in before.Keys.Where(k => !after.ContainsKey(k)))
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(partition, gone), Azure.ETag.All));
            }

            foreach ((string added, DateTimeOffset until) in after.Where(r => !before.ContainsKey(r.Key)))
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.UpsertReplace, new TableEntity(partition, added) { ["x"] = Values.Ticks(until) }));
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

    // The entry's index rows and the time each lapses: its committed side while it contributes, and its pending side.
    // Both on one side get one row each (their expiries differ, or they are one row).
    private static Dictionary<string, DateTimeOffset> IndexRows(DirectionEntry entry)
    {
        Dictionary<string, DateTimeOffset> rows = new(StringComparer.Ordinal);
        if (entry.Contributes)
        {
            rows[IndexKey(entry.OwnerId, entry.Side, entry.ExpiresAt, entry)] = entry.ExpiresAt;
        }

        foreach (DirectionPending pending in entry.ContributingPending)
        {
            rows[IndexKey(pending.OwnerId, pending.Side, pending.Until, entry)] = pending.Until;
        }

        return rows;
    }

    // Latest expiry first: the ticks inverted, zero-padded.
    private static string IndexKey(QxId ownerId, MarketSide side, DateTimeOffset until, DirectionEntry entry) =>
        string.Create(CultureInfo.InvariantCulture, $"{SidePrefix(ownerId, side)}{DateTimeOffset.MaxValue.UtcTicks - until.UtcTicks:D19}:{entry.ThesisId}");

    private static TableEntity ToRow(string partition, string rowKey, DirectionEntry entry)
    {
        TableEntity row = new(partition, rowKey)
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
        if (entry.Pending.Count > 0)
        {
            row["pd"] = string.Join(';', entry.Pending.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Version},{p.OwnerId},{(int)p.Side},{p.Until.UtcTicks}")));
        }

        return row;
    }

    private static DirectionEntry ToEntry(TableEntity row, InstrumentRef instrument) => new(
        instrument,
        Values.Id(row, "i"),
        row.GetInt32("v") ?? 0,
        Values.Id(row, "o"),
        (MarketSide)(row.GetInt32("s") ?? 0),
        Values.Time(row, "x"),
        row.GetBoolean("k") == true,
        row.GetBoolean("h") == true,
        row.GetInt64("g") ?? 0)
    {
        Pending = row.GetString("pd") is { Length: > 0 } pending
            ? DirectionPendingSides.Of(pending.Split(';').Select(ToPending))
            : DirectionPendingSides.None,
    };

    // One pending side as the pd column writes it: version, owner, side and lapse ticks.
    private static DirectionPending ToPending(string value)
    {
        string[] parts = value.Split(',');
        return parts.Length == 4
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            && QxId.TryParse(parts[1], out QxId owner)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int side)
            && long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            ? new DirectionPending(version, owner, (MarketSide)side, new DateTimeOffset(ticks, TimeSpan.Zero))
            : throw new InvalidDataException($"A pending direction side is malformed: {value}");
    }
}
