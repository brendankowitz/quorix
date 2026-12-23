// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ISearchWordStore"/>.</summary>
public sealed class InMemorySearchWordStore(InMemoryDatabase database) : ISearchWordStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task SaveAsync(SearchEntry entry, IReadOnlyCollection<string> words, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(words);
        string position = OrderKeys.SearchPosition(entry.Node);
        lock (_db.Gate)
        {
            foreach (string word in words)
            {
                if (!_db.SearchWords.TryGetValue(word, out SortedDictionary<string, SearchEntry>? rows))
                {
                    _db.SearchWords[word] = rows = new SortedDictionary<string, SearchEntry>(StringComparer.Ordinal);
                }

                if (!rows.TryGetValue(position, out SearchEntry? stored) || stored.Version <= entry.Version)
                {
                    rows[position] = entry;
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SearchRow>> ListAsync(string word, string? from, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<SearchRow>>(
                _db.SearchWords.TryGetValue(word, out SortedDictionary<string, SearchEntry>? rows)
                    ? [.. rows.Where(r => from is null || string.CompareOrdinal(r.Key, from) >= 0).Take(limit).Select(r => new SearchRow(r.Key, r.Value))]
                    : []);
        }
    }
}
