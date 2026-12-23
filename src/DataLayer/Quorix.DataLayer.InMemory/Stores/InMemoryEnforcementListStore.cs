// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IEnforcementListStore"/>.</summary>
public sealed class InMemoryEnforcementListStore(InMemoryDatabase database) : IEnforcementListStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> TryAddAsync(EnforcementListEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.EnforcementList.TryAdd(
                OrderKeys.EnforcementList(entry.ListingId, entry.Tiebreak),
                entry with { ListedAt = entry.ListedAt ?? _db.Clock.GetUtcNow() }) ? WriteOutcome.Created : WriteOutcome.AlreadyExists);
        }
    }

    public Task<Page<StoredEnforcementListEntry>> ListAsync(DateTimeOffset from, DateTimeOffset before, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        (string first, string end) = OrderKeys.EnforcementListRange(from, before);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"enforcement-list:{first}:{end}",
                _db.EnforcementList
                    .Where(r => string.CompareOrdinal(r.Key, first) >= 0 && string.CompareOrdinal(r.Key, end) < 0)
                    .Select(r => (r.Key, new StoredEnforcementListEntry(r.Key, new EnforcementListPlace(r.Value.ListingId, r.Value.Tiebreak), r.Value, r.Value.ListedAt))),
                limit,
                continuationToken));
        }
    }
}
