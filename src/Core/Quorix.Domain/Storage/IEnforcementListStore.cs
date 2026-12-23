// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The enforcement ledger: which actions to consider, latest <see cref="EnforcementListEntry.ListingId"/> first. How an
/// action was appealed and whether it still stands change after its row is written, so the read takes them from
/// <see cref="IEnforcementStore"/>. A row whose action was never recorded shows nothing.
/// Storage contract: one partition, one row per action, inserted if absent and never updated.
/// </summary>
public interface IEnforcementListStore
{
    /// <summary>
    /// Inserts <paramref name="entry"/>: <see cref="WriteOutcome.Created"/>, or <see cref="WriteOutcome.AlreadyExists"/>
    /// when the action has a row. The first row stays as it is: a later writer may know another owner or time, which is
    /// no conflict.
    /// </summary>
    Task<WriteOutcome> TryAddAsync(EnforcementListEntry entry, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the rows whose listing ID has a time from <paramref name="from"/> up to but not including
    /// <paramref name="before"/>, latest first. A page may be empty while a token is still returned. A token belongs to
    /// the range it was returned for.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned for this range.</exception>
    Task<Page<StoredEnforcementListEntry>> ListAsync(DateTimeOffset from, DateTimeOffset before, int limit, string? continuationToken, CancellationToken cancellationToken);
}
