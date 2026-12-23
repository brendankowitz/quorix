// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// The bounded walk behind the public lists (learnings, agents). The listing says which rows exist, newest first;
/// whether a reader may see one is decided as it is read, so a page can be short or empty and still have more.
/// </summary>
internal static class NewestFirstList
{
    /// <summary>
    /// Examines rows after <paramref name="start"/> one at a time until a limit is reached or the listing ends.
    /// Returns null when the storage position in <paramref name="start"/> is refused.
    /// </summary>
    /// <param name="start">Where a previous page stopped, or null for the first page.</param>
    /// <param name="limits">What one page may return and read.</param>
    /// <param name="list">Reads one listing page of the given size.</param>
    /// <param name="idOf">The ID a row is ordered by, or null for a damaged row without one, which no cursor names.
    /// One that follows a full page is still matched, so <paramref name="match"/> must read nothing for it.</param>
    /// <param name="match">The item a row shows, or null when it is left out.</param>
    public static async Task<NewestFirstPage<TItem>?> ReadAsync<TRow, TItem>(
        ListCursor? start,
        NewestFirstLimits limits,
        Func<int, string?, Task<Page<TRow>>> list,
        Func<TRow, QxId?> idOf,
        Func<TRow, Task<TItem?>> match)
        where TItem : class
    {
        string? token = start?.PageToken;
        QxId? last = start?.LastExamined;
        QxId? resumeAfter = last;
        List<TItem> items = [];
        int scanned = 0;
        for (int pages = 0; ; pages++)
        {
            if (items.Count == limits.Items || scanned == limits.Rows || pages == limits.ListingPages)
            {
                return new NewestFirstPage<TItem>(items, PositionOf(token, last));
            }

            Page<TRow> page;
            try
            {
                page = await list(limits.ListingPageSize, token);
            }
            catch (ArgumentException) when (pages == 0 && token is not null)
            {
                return null;
            }

            // Rows at or above the last examined ID were already passed, or were added after that page. Skipping them
            // keeps a later page from repeating the newest rows when the earlier ID has moved out of the page the
            // cursor names.
            foreach (TRow row in page.Items)
            {
                QxId? id = idOf(row);
                if (resumeAfter is { } after && (id is null || id >= after))
                {
                    continue;
                }

                resumeAfter = null;
                if (items.Count == limits.Items || scanned == limits.Rows)
                {
                    if (id is null)
                    {
                        // The next page resumes after an ID, so it would pass over this row without reporting it.
                        await match(row);
                        continue;
                    }

                    return new NewestFirstPage<TItem>(items, PositionOf(token, last));
                }

                scanned++;
                last = id ?? last;
                if (await match(row) is { } item)
                {
                    items.Add(item);
                }
            }

            if (page.ContinuationToken is null)
            {
                return new NewestFirstPage<TItem>(items, null);
            }

            token = page.ContinuationToken;

            // Keep the last examined ID until a row older than it has been found. A read can skip every page it is
            // allowed to scan when many newer rows were added, and the next cursor still needs that ID so those
            // earlier rows are not shown again.
            if (resumeAfter is null)
            {
                last = null;
            }
        }
    }

    private static ListCursor? PositionOf(string? token, QxId? last) => token is null && last is null ? null : new ListCursor(token, last);
}

/// <summary>What one page of a public list may return and read.</summary>
/// <param name="Items">The most items returned.</param>
/// <param name="Rows">The most listing rows examined, not counting damaged rows without an ID that follow the last one.</param>
/// <param name="ListingPages">The most listing reads.</param>
/// <param name="ListingPageSize">Rows asked of the listing per read.</param>
internal readonly record struct NewestFirstLimits(int Items, int Rows, int ListingPages, int ListingPageSize);

/// <summary>One page of a public list, and where the next one starts (null at the end).</summary>
internal sealed record NewestFirstPage<TItem>(IReadOnlyList<TItem> Items, ListCursor? Next);
