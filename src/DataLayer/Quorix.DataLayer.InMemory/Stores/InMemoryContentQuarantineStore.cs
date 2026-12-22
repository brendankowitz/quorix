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
        lock (_db.Gate)
        {
            if (_db.ContentQuarantines.TryGetValue((entry.AgentId, entry.ActionId), out ContentQuarantinePointer? stored))
            {
                return Task.FromResult(stored == entry ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.ContentQuarantines[(entry.AgentId, entry.ActionId)] = entry;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"content-quarantine:{agentId}:{notBefore.UtcTicks}",
                _db.ContentQuarantines.Values
                    .Where(p => p.AgentId == agentId && p.StartsAt >= notBefore)
                    .Select(p => (OrderKeys.ReverseTime(p.ActionId), p)),
                limit,
                continuationToken));
        }
    }
}
