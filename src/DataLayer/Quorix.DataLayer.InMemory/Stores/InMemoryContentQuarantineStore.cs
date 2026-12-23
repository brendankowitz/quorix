// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IContentQuarantineStore"/>.</summary>
public sealed class InMemoryContentQuarantineStore(InMemoryDatabase database) : IContentQuarantineStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        (QxId, string) key = (entry.AgentId, OrderKeys.ContentQuarantine(entry.Cursor));
        lock (_db.Gate)
        {
            if (_db.ContentQuarantines.TryGetValue(key, out ContentQuarantinePointer? stored))
            {
                return Task.FromResult(stored == entry ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.ContentQuarantines[key] = entry;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, ContentQuarantineCursor? before = null)
    {
        string? shown = before is null ? null : OrderKeys.ContentQuarantine(before);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"content-quarantine:{agentId}:{notBefore.UtcTicks}:{before}",
                _db.ContentQuarantines
                    .Where(p => p.Key.Agent == agentId && p.Value.StartsAt >= notBefore && (shown is null || string.CompareOrdinal(p.Key.Key, shown) > 0))
                    .Select(p => (p.Key.Key, p.Value)),
                limit,
                continuationToken));
        }
    }
}
