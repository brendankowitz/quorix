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

/// <summary><see cref="IEnforcementListStore"/> over the <c>EnforcementList</c> table: partition <c>all</c>, latest listing ID first.</summary>
public sealed class AzureEnforcementListStore(StorageTables tables) : IEnforcementListStore
{
    /// <summary>The one listing partition.</summary>
    public const string Partition = "all";

    // The length of each half of a row key: 16 hex digits, on either side of a colon.
    private const int HexLength = 16;

    // Not "o": the first build wrote there the agent's owner at the time of its rebuild, who may have claimed the agent after
    // the action. Rows are never written again, so an owner under the old name is not read and counts for nobody.
    private const string Owner = "ow";

    // Not "lt": the first build's rebuild wrote there the time of the action, so a row it added to a week already shown would
    // not count as late. Without this one, which only a caller that names a time sets, it is the service time of the insert.
    private const string Listed = "la";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> TryAddAsync(EnforcementListEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        TableEntity row = new TableEntity(Partition, OrderKeys.EnforcementList(entry.ListingId, entry.Tiebreak))
        {
            ["i"] = entry.ActionId.ToString(),
            ["sj"] = entry.Subject.ToString(),
            ["st"] = (int)entry.Step,
            [Owner] = entry.OwnerId?.ToString(),

            [Listed] = entry.ListedAt is { } listedAt ? Values.Ticks(listedAt) : null,
        }.Pruned();
        return await _tables.EnforcementList.TryAddAsync(row, cancellationToken) is null ? WriteOutcome.AlreadyExists : WriteOutcome.Created;
    }

    public async Task<Page<StoredEnforcementListEntry>> ListAsync(DateTimeOffset from, DateTimeOffset before, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        (string first, string end) = OrderKeys.EnforcementListRange(from, before);
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {Partition} and RowKey ge {first} and RowKey lt {end}");
        Page<TableEntity> page = await _tables.EnforcementList.QueryFilteredPageAsync(filter, $"{Partition}\n{first}\n{end}", limit, continuationToken, cancellationToken);
        return new Page<StoredEnforcementListEntry>([.. page.Items.Select(Read)], page.ContinuationToken);
    }

    // The place comes from the key, and the time from the service when the stored one is damaged, so both hold for a damaged row too.
    private static StoredEnforcementListEntry Read(TableEntity row)
    {
        DateTimeOffset? listedAt = Values.TryRead(row, ListedAt, out DateTimeOffset time) ? time : row.Timestamp;
        if (row.RowKey.Length != (2 * HexLength) + 1 || row.RowKey[HexLength] != ':'
            || !TryHex(row.RowKey.AsSpan(0, HexLength), out ulong reversed) || !TryHex(row.RowKey.AsSpan(HexLength + 1), out ulong tiebreak))
        {
            return new(row.RowKey, null, null, listedAt);
        }

        EnforcementListPlace place = new(new QxId(ulong.MaxValue - reversed), tiebreak);
        try
        {
            return new(row.RowKey, place, new EnforcementListEntry(
                place.ListingId, place.Tiebreak, Values.Id(row, "i"), Values.Node(row, "sj"), Values.Enum<SanctionStep>(row, "st"), Values.OptionalId(row, Owner), ListedAt(row)), listedAt);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            return new(row.RowKey, place, null, listedAt);
        }
    }

    private static DateTimeOffset ListedAt(TableEntity row) =>
        Values.OptionalTime(row, Listed) ?? row.Timestamp ?? throw new InvalidOperationException($"The table service returned row {row.RowKey} without a Timestamp.");

    private static bool TryHex(ReadOnlySpan<char> digits, out ulong value) =>
        ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
}
