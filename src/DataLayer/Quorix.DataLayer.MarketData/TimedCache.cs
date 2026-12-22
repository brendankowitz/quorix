// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// Caches one load per key for a fixed time, sharing a load in flight between callers. A load that fails is not kept,
/// so the next caller tries again.
/// </summary>
internal sealed class TimedCache<TKey, TValue>(TimeSpan lifetime, TimeProvider timeProvider)
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, (DateTimeOffset Expires, Task<TValue> Load)> _entries = new();

    public async Task<TValue> GetAsync(TKey key, Func<Task<TValue>> load)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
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
