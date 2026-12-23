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

    private const int ReverseLength = 16;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> TryAddAsync(EnforcementListEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        TableEntity row = new TableEntity(Partition, OrderKeys.EnforcementList(entry.ListingId, entry.ActionId))
        {
            ["i"] = entry.ActionId.ToString(),
            ["sj"] = entry.Subject.ToString(),
            ["st"] = (int)entry.Step,
            ["o"] = entry.OwnerId?.ToString(),
            ["la"] = Values.Ticks(entry.ListedAt),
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

    // The order comes from the key, so it holds for a row whose properties are damaged too.
    private static StoredEnforcementListEntry Read(TableEntity row)
    {
        ulong reversed = ulong.Parse(row.RowKey.AsSpan(0, ReverseLength), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        QxId listingId = new(ulong.MaxValue - reversed);
        try
        {
            return new(listingId, new EnforcementListEntry(
                listingId, Values.Id(row, "i"), Values.Node(row, "sj"), Values.Enum<SanctionStep>(row, "st"), Values.OptionalId(row, "o"), Values.Time(row, "la")));
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            return new(listingId, null);
        }
    }
}
