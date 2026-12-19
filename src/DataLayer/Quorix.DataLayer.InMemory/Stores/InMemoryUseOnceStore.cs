// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IUseOnceStore"/>: one entry per key, kept until purged.</summary>
public sealed class InMemoryUseOnceStore(InMemoryDatabase database) : IUseOnceStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> TryUseAsync(UseOnceKey key, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.UseOnce.TryAdd((key.Kind, key.Agent, key.Value), expiresAt));
        }
    }

    public Task<int> PurgeExpiredAsync(UseOnceKey near, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(near);
        lock (_db.Gate)
        {
            // The same partitions as the Azure adapter: an agent's markers, or one anonymous kind's bucket.
            List<(UseOnceKind Kind, Domain.Identifiers.QxId? Agent, Domain.Identifiers.ContentHash Value)> expired = [.. _db.UseOnce
                .Where(m => m.Value <= now && (near.Agent is { } agent
                    ? m.Key.Agent == agent
                    : m.Key.Agent is null && m.Key.Kind == near.Kind && string.CompareOrdinal(m.Key.Value.Value, 0, near.Value.Value, 0, 2) == 0))
                .Select(m => m.Key)];
            foreach ((UseOnceKind, Domain.Identifiers.QxId?, Domain.Identifiers.ContentHash) key in expired)
            {
                _db.UseOnce.Remove(key);
            }

            return Task.FromResult(expired.Count);
        }
    }
}
