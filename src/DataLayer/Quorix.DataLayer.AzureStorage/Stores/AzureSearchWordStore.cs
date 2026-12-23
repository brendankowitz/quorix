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

    /// <summary>Lost races for one row before giving up; each one means another writer of the same item got through.</summary>
    private const int MaxAttempts = 8;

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
            async (word, ct) => await SaveAsync(word, rowKey, entry, ct));
    }

    public async Task<IReadOnlyList<SearchRow>> ListAsync(string word, string? from, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        List<TableEntity> rows = await _tables.SearchWords.TakeRangeAsync(word, from ?? First, End, limit, cancellationToken, TablePaging.SearchPages);
        return [.. rows.Select(row => new SearchRow(row.RowKey, ToEntry(row)))];
    }

    // Insert first: most writes are an item's first. The version is read by itself, so that a row damaged elsewhere
    // still keeps an older version out; a row without a readable version is replaced.
    private async Task SaveAsync(string word, string rowKey, SearchEntry entry, CancellationToken cancellationToken)
    {
        TableEntity row = Entity(word, rowKey, entry);
        VersionToken? expected = null;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            ConditionalWriteResult result = await _tables.SearchWords.SaveAsync(row, expected, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return;
            }

            TableEntity? stored = await _tables.SearchWords.GetAsync(word, rowKey, cancellationToken);
            if (stored is not null && stored.TryGetValue("v", out object? version) && version is int later && later > entry.Version)
            {
                return;
            }

            expected = stored?.Token();
        }

        throw new InvalidOperationException($"The search row of {entry.Node} changed on each of {MaxAttempts} attempts; write it again.");
    }

    private static TableEntity Entity(string word, string rowKey, SearchEntry entry)
    {
        TableEntity row = new(word, rowKey)
        {
            ["v"] = entry.Version,
            ["a"] = entry.AgentId.ToString(),
            ["cx"] = entry.Context.Canonical,
            ["vo"] = entry.Vocabulary,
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
                ? new SearchEntry(node, Values.Int(row, "v"), Values.Id(row, "a"), row.ContainsKey("i") ? Values.Instrument(row, "i") : null, Values.Context(row, "cx"), Values.String(row, "vo"))
                : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
