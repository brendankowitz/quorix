// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="ILearningListStore"/> over the <c>LearningList</c> table: partition <c>all</c>, newest first.</summary>
public sealed class AzureLearningListStore(StorageTables tables) : ILearningListStore
{
    /// <summary>The one listing partition.</summary>
    public const string Partition = "all";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> TryAddAsync(LearningListEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ContentHash hash = Hash(entry);
        return Writes.InsertImmutableAsync(_tables.LearningList, Entity(entry, hash), hash, cancellationToken);
    }

    public async Task<Page<LearningListEntry>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.LearningList.QueryPageAsync(Partition, null, limit, continuationToken, cancellationToken);
        return new Page<LearningListEntry>([.. page.Items.Select(ToEntry)], page.ContinuationToken);
    }

    /// <summary>Row key: reverse ID, then the ID, so newer learnings sort first.</summary>
    public static string RowKey(QxId id) => $"{StorageKeys.ReverseTime(id)}:{id}";

    private static TableEntity Entity(LearningListEntry entry, ContentHash hash) =>
        new(Partition, RowKey(entry.Id))
        {
            ["i"] = entry.Id.ToString(),
            ["a"] = entry.AgentId.ToString(),
            ["o"] = entry.OwnerId.ToString(),
            ["dr"] = (int)entry.Direction,
            ["pm"] = (int)entry.Adjustment.Parameter,
            ["dl"] = entry.Adjustment.Delta.Micros,
            ["cx"] = entry.Context.Canonical,
            ["p"] = Values.Ticks(entry.PublishedAt),
            ["cd"] = entry.Statement,
            ["h"] = hash.Value,
        };

    private static LearningListEntry ToEntry(TableEntity row) => new(
        Values.Id(row, "i"),
        Values.Id(row, "a"),
        Values.Id(row, "o"),
        Values.Enum<LearningDirection>(row, "dr"),
        new ParameterAdjustment(Values.Enum<StrategyParameter>(row, "pm"), new MetricValue(Values.Long(row, "dl"))),
        Values.Context(row, "cx"),
        Values.Time(row, "p"),
        Values.String(row, "cd"));

    private static ContentHash Hash(LearningListEntry entry)
    {
        string canonical = string.Join(
            '\n',
            entry.Id,
            entry.AgentId,
            entry.OwnerId,
            ((int)entry.Direction).ToString(CultureInfo.InvariantCulture),
            ((int)entry.Adjustment.Parameter).ToString(CultureInfo.InvariantCulture),
            entry.Adjustment.Delta.Micros.ToString(CultureInfo.InvariantCulture),
            entry.Context.Canonical,
            entry.PublishedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
            entry.Statement);
        return ContentHash.Of(System.Text.Encoding.UTF8.GetBytes(canonical));
    }
}
