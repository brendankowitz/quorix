// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The public learnings list. One partition, newest first. Rows are inserted and never updated: the
/// fields they hold do not change after publish.
/// </summary>
public interface ILearningListStore
{
    /// <summary>
    /// Inserts <paramref name="entry"/> if its learning is absent. The same entry again is
    /// <see cref="WriteOutcome.AlreadyExists"/>; a different entry under the same learning is
    /// <see cref="WriteOutcome.Conflict"/>.
    /// </summary>
    Task<WriteOutcome> TryAddAsync(LearningListEntry entry, CancellationToken cancellationToken);

    /// <summary>One page of listing rows, newest first. A page may be empty while a token is still returned.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<LearningListEntry>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken);
}
