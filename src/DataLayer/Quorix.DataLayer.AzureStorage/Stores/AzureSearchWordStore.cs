// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="ISearchWordStore"/> over the <c>SearchWords</c> table: a partition per word, newest item first.</summary>
public sealed class AzureSearchWordStore(StorageTables tables) : ISearchWordStore
{
    /// <summary>Writes in flight at once for one item: each word is another partition, so they cannot be one batch.</summary>
    private const int Parallelism = 8;

    // Every row key starts with an upper-case hex digit.
    private const string First = "0";
    private const string End = "G";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task SaveAsync(SearchEntry entry, IReadOnlyCollection<string> words, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(words);
        string rowKey = OrderKeys.SearchPosition(entry.Node);
        return Parallel.ForEachAsync(
            words.Distinct(StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
            async (word, ct) => await _tables.SearchWords.UpsertEntityAsync(Entity(word, rowKey, entry), TableUpdateMode.Replace, ct));
    }

    public async Task<IReadOnlyList<SearchRow>> ListAsync(string word, string? from, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        List<TableEntity> rows = await _tables.SearchWords.TakeRangeAsync(word, from ?? First, End, limit, cancellationToken);
        return [.. rows.Select(row => new SearchRow(row.RowKey, ToEntry(row)))];
    }

    private static TableEntity Entity(string word, string rowKey, SearchEntry entry)
    {
        TableEntity row = new(word, rowKey)
        {
            ["a"] = entry.AgentId.ToString(),
            ["cx"] = entry.Context.Canonical,
        };
        if (entry.Instrument is { } instrument)
        {
            row["i"] = instrument.ToString();
        }

        return row;
    }

    /// <summary>The row's entry, or null when it is damaged: one bad row must not take the word's whole list with it.</summary>
    private static SearchEntry? ToEntry(TableEntity row)
    {
        try
        {
            return OrderKeys.TryParseSearchPosition(row.RowKey, out NodeRef node)
                ? new SearchEntry(node, Values.Id(row, "a"), row.ContainsKey("i") ? Values.Instrument(row, "i") : null, Values.Context(row, "cx"))
                : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
