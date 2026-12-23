// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>A word index that runs <see cref="AfterSave"/> after each write, for races and faults.</summary>
internal sealed class HookedSearchWordStore : ISearchWordStore
{
    /// <summary>The store behind it; the host's own.</summary>
    public ISearchWordStore Inner { get; set; } = null!;

    /// <summary>Runs after each write with the entry and the number of writes so far.</summary>
    public Func<SearchEntry, int, Task>? AfterSave { get; set; }

    public int Saves { get; private set; }

    public async Task SaveAsync(SearchEntry entry, IReadOnlyCollection<string> words, CancellationToken cancellationToken)
    {
        await Inner.SaveAsync(entry, words, cancellationToken);
        Saves++;
        if (AfterSave is { } after)
        {
            await after(entry, Saves);
        }
    }

    public Task<IReadOnlyList<SearchRow>> ListAsync(string word, string? from, int limit, CancellationToken cancellationToken) =>
        Inner.ListAsync(word, from, limit, cancellationToken);
}
