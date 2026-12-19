// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads the head of a paged list. A store may return a page with fewer items than asked, or none, while it still
/// returns a token (<see cref="Page{T}"/>), so "the first n items" is never one page: these follow the token until
/// enough items are read, the list ends, or <c>maxPages</c> pages (empty ones included) were read.
/// </summary>
public static class PageReads
{
    /// <summary>
    /// Up to <paramref name="max"/> items from the start of the list <paramref name="read"/> pages through (given the
    /// token of the page to read and how many items are still wanted), and whether the read stopped at
    /// <paramref name="maxPages"/> with the list not ended and fewer than <paramref name="max"/> items.
    /// </summary>
    public static async Task<(IReadOnlyList<T> Items, bool Cut)> HeadAsync<T>(Func<string?, int, Task<Page<T>>> read, int max, int maxPages)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
        List<T> items = [];
        string? token = null;
        for (int pages = 0; pages < maxPages; pages++)
        {
            Page<T> page = await read(token, max - items.Count);
            items.AddRange(page.Items.Take(max - items.Count));
            token = page.ContinuationToken;
            if (items.Count >= max || token is null)
            {
                return (items, false);
            }
        }

        return (items, true);
    }
}
