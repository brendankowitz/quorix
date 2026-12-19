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
/// a <c>t:{thesis}</c> entry per thesis (with its pending sides, if any, in <c>pd</c>:
/// <c>version,owner,side,expiry ticks,lapse ticks</c> separated by <c>;</c>), an index row
/// <c>o:{owner}:{side}:{inverted expiry}:{thesis}</c> for its committed side while it contributes (directional, shown,
/// not killed), and one <c>o:{owner}:{side}:{inverted expiry}:{thesis}:p{version}</c> for each pending side, carrying its
/// thesis and version (<c>pi</c>, <c>pv</c>) and lapse (<c>l</c>). An owner's latest-expiring side is the first row of one
/// prefix that counts: a committed row always does, a pending row until it lapses and after that only while its version
/// is stored in the <c>Theses</c> table (one point read per lapsed row passed, read through every page). The entry and
/// its index rows change in one transaction, conditional on the entry read.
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
            Dictionary<string, TableEntity> before = stored is null ? [] : IndexRows(partition, stored);
            Dictionary<string, TableEntity> after = IndexRows(partition, merged);
            foreach (string gone in before.Keys.Where(k => !after.ContainsKey(k)))
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(partition, gone), Azure.ETag.All));
            }

            // A row added, or one whose lapse was renewed.
            foreach (TableEntity index in after.Where(r => !before.TryGetValue(r.Key, out TableEntity? old) || !Equals(old["l"] as long?, r.Value["l"] as long?)).Select(r => r.Value))
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.UpsertReplace, index));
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

    public async Task<OwnerDirections> GetOwnerAsync(InstrumentRef instrument, QxId ownerId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        string partition = Partition(instrument);
        Task<DateTimeOffset?> bull = LatestAsync(partition, SidePrefix(ownerId, MarketSide.Bull), asOf, cancellationToken);
        Task<DateTimeOffset?> bear = LatestAsync(partition, SidePrefix(ownerId, MarketSide.Bear), asOf, cancellationToken);
        return new OwnerDirections(await bull, await bear);
    }

    private async Task<DateTimeOffset?> LatestAsync(string partition, string prefix, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        TableEntity? first = await _tables.Aggregates.FirstMatchingAsync(partition, prefix, (row, ct) => CountsAsync(row, asOf, ct), cancellationToken);
        return first is null ? null : Values.Time(first, "x");
    }

    // A committed row counts; a pending one until it lapses, and after that only while its version is stored.
    private async ValueTask<bool> CountsAsync(TableEntity row, DateTimeOffset asOf, CancellationToken cancellationToken) =>
        row.GetInt64("l") is not { } lapse
        || lapse > asOf.UtcTicks
        || await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(Values.Id(row, "pi")), StorageKeys.VersionRow(row.GetInt32("pv") ?? 0), cancellationToken) is not null;

    private static string Partition(InstrumentRef instrument) => $"dir:{StorageKeys.InstrumentPartition(instrument)}";

    private static string SidePrefix(QxId ownerId, MarketSide side) => string.Create(CultureInfo.InvariantCulture, $"o:{ownerId}:{(int)side}:");

    // The entry's index rows: its committed side while it contributes, and each pending side, one row per version.
    private static Dictionary<string, TableEntity> IndexRows(string partition, DirectionEntry entry)
    {
        Dictionary<string, TableEntity> rows = new(StringComparer.Ordinal);
        if (entry.Contributes)
        {
            string key = IndexKey(entry.OwnerId, entry.Side, entry.ExpiresAt, entry);
            rows[key] = new TableEntity(partition, key) { ["x"] = Values.Ticks(entry.ExpiresAt) };
        }

        foreach (DirectionPending pending in entry.ContributingPending)
        {
            string key = string.Create(CultureInfo.InvariantCulture, $"{IndexKey(pending.OwnerId, pending.Side, pending.Until, entry)}:p{pending.Version}");
            rows[key] = new TableEntity(partition, key)
            {
                ["x"] = Values.Ticks(pending.Until),
                ["l"] = pending.LapsesAt.UtcTicks,
                ["pi"] = entry.ThesisId.ToString(),
                ["pv"] = pending.Version,
            };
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
            row["pd"] = string.Join(';', entry.Pending.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Version},{p.OwnerId},{(int)p.Side},{p.Until.UtcTicks},{p.LapsesAt.UtcTicks}")));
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

    // One pending side as the pd column writes it: version, owner, side, expiry ticks and lapse ticks.
    private static DirectionPending ToPending(string value)
    {
        string[] parts = value.Split(',');
        return parts.Length == 5
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            && QxId.TryParse(parts[1], out QxId owner)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int side)
            && long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long until)
            && long.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out long lapses)
            ? new DirectionPending(version, owner, (MarketSide)side, new DateTimeOffset(until, TimeSpan.Zero), new DateTimeOffset(lapses, TimeSpan.Zero))
            : throw new InvalidDataException($"A pending direction side is malformed: {value}");
    }
}
