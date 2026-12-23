// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The word index behind keyword search: for each word, the items that contain it, newest first. A row never makes an
/// item visible: bans, quarantine and the current text are checked when a search is read, not here.
/// Storage contract: one partition per word, one row per item in it, replaced by the same or a later version. Rows are never deleted, so
/// a word a later version dropped keeps its row and the reader finds that the text no longer has it.
/// </summary>
public interface ISearchWordStore
{
    /// <summary>
    /// Lists <paramref name="entry"/> under each of <paramref name="words"/>, replacing the item's row there
    /// unless it is of a later version: a writer that is behind never undoes one that is ahead. Idempotent. Not atomic: a fault part way leaves some words written, and the caller runs it again.
    /// </summary>
    /// <param name="entry">The item.</param>
    /// <param name="words">Word keys: letters and digits after a rules version, as the Application builds them.</param>
    /// <param name="cancellationToken">Cancels the writes not yet started.</param>
    Task SaveAsync(SearchEntry entry, IReadOnlyCollection<string> words, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> rows of <paramref name="word"/> in position order, from <paramref name="from"/>
    /// (included; null starts at the newest). Fewer than <paramref name="limit"/> means the list ended.
    /// </summary>
    Task<IReadOnlyList<SearchRow>> ListAsync(string word, string? from, int limit, CancellationToken cancellationToken);
}
