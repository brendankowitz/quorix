// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// Caches one load per key for a fixed time, sharing a load in flight between callers. A load that fails is not kept,
/// so the next caller tries again. Expired entries are dropped whenever a new load starts, so the cache holds only
/// what was loaded within one lifetime.
/// </summary>
internal sealed class TimedCache<TKey, TValue>(TimeSpan lifetime, TimeProvider timeProvider)
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, (DateTimeOffset Expires, Task<TValue> Load)> _entries = new();

    public async Task<TValue> GetAsync(TKey key, Func<Task<TValue>> load)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (!_entries.TryGetValue(key, out (DateTimeOffset Expires, Task<TValue> Load) cached) || cached.Expires <= now)
        {
            foreach (KeyValuePair<TKey, (DateTimeOffset Expires, Task<TValue> Load)> expired in _entries.Where(e => e.Value.Expires <= now))
            {
                _entries.TryRemove(expired);
            }
        }

        (DateTimeOffset Expires, Task<TValue> Load) entry = _entries.AddOrUpdate(
            key,
            _ => (now + lifetime, load()),
            (_, existing) => existing.Expires > now ? existing : (now + lifetime, load()));
        try
        {
            return await entry.Load;
        }
        catch
        {
            _entries.TryRemove(new KeyValuePair<TKey, (DateTimeOffset, Task<TValue>)>(key, entry));
            throw;
        }
    }
}
