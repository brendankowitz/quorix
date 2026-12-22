// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// Caches one load per key for a fixed time, sharing a load in flight between callers. A caller may require a load
/// started no earlier than a given time; an older one is replaced. A load that fails is not kept, so the next caller
/// tries again. Expired entries are dropped whenever a new load starts, so the cache holds only
/// what was loaded within one lifetime. A load is started only by the entry stored for its key: the dictionary may run
/// its factories more than once when callers race, so they build only a deferred load, and the losers' never start.
/// </summary>
internal sealed class TimedCache<TKey, TValue>(TimeSpan lifetime, TimeProvider timeProvider)
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, (DateTimeOffset Loaded, Lazy<Task<TValue>> Load)> _entries = new();

    /// <summary>
    /// The value for <paramref name="key"/>, loaded within the lifetime and no earlier than <paramref name="notBefore"/>
    /// (when given); otherwise it is loaded again.
    /// </summary>
    public async Task<TValue> GetAsync(TKey key, Func<Task<TValue>> load, DateTimeOffset? notBefore = null)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        bool Fresh((DateTimeOffset Loaded, Lazy<Task<TValue>> Load) entry) => entry.Loaded + lifetime > now && (notBefore is not { } bound || entry.Loaded >= bound);
        if (!_entries.TryGetValue(key, out (DateTimeOffset Loaded, Lazy<Task<TValue>> Load) cached) || !Fresh(cached))
        {
            foreach (KeyValuePair<TKey, (DateTimeOffset Loaded, Lazy<Task<TValue>> Load)> expired in _entries.Where(e => e.Value.Loaded + lifetime <= now))
            {
                _entries.TryRemove(expired);
            }
        }

        (DateTimeOffset Loaded, Lazy<Task<TValue>> Load) entry = _entries.AddOrUpdate(
            key,
            _ => (now, new Lazy<Task<TValue>>(load)),
            (_, existing) => Fresh(existing) ? existing : (now, new Lazy<Task<TValue>>(load)));
        try
        {
            return await entry.Load.Value;
        }
        catch
        {
            _entries.TryRemove(new KeyValuePair<TKey, (DateTimeOffset, Lazy<Task<TValue>>)>(key, entry));
            throw;
        }
    }
}
