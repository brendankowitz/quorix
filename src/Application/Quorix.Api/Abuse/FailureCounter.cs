// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;

namespace Quorix.Api.Abuse;

/// <summary>
/// Counts failures per key in a fixed window and trips a key for <c>duration</c> once it reaches
/// <c>threshold</c> failures in one window. In memory and per replica; bounded at <see cref="MaxEntries"/>
/// keys (idle, untripped keys are pruned first, at most once per <see cref="FullPruneInterval"/> when a new
/// key finds it full, and new keys are not tracked while it is still full).
/// </summary>
internal sealed class FailureCounter(int threshold, TimeSpan window, TimeSpan duration, TimeProvider timeProvider, int maxEntries = FailureCounter.MaxEntries)
{
    public const int MaxEntries = 100_000;

    /// <summary>A full counter is scanned for idle keys at most once per this interval.</summary>
    public static readonly TimeSpan FullPruneInterval = TimeSpan.FromSeconds(1);

    private int _fullScans;

    // UtcTicks of the last full-capacity prune; 0 (year 1) lets the first one run.
    private long _lastFullPruneTicks;

    /// <summary>How many times a new key found the counter full and scanned it (a test seam).</summary>
    internal int FullScans => Volatile.Read(ref _fullScans);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _recorded;

    // ConcurrentDictionary.Count takes every lock; this counter is kept beside it instead.
    private int _count;

    public bool IsTripped(string key) =>
        _entries.TryGetValue(key, out Entry? entry) && entry.TrippedUntil > timeProvider.GetUtcNow();

    /// <summary>Counts one failure; true when it tripped the key.</summary>
    public bool Record(string key)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (Interlocked.Increment(ref _recorded) % 4096 == 0)
        {
            Prune(now);
        }

        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            if (Volatile.Read(ref _count) >= maxEntries)
            {
                // Scanning on every new key while full would let an attack holding the counter full make each
                // request walk every entry; one thread scans per interval, and the rest go untracked meanwhile.
                if (!TryClaimFullPrune(now))
                {
                    return false;
                }

                Interlocked.Increment(ref _fullScans);
                Prune(now);
                if (Volatile.Read(ref _count) >= maxEntries)
                {
                    return false;
                }
            }

            Entry created = new(now);
            entry = _entries.GetOrAdd(key, created);
            if (ReferenceEquals(entry, created))
            {
                Interlocked.Increment(ref _count);
            }
        }

        lock (entry)
        {
            if (now - entry.WindowStart > window)
            {
                (entry.WindowStart, entry.Failures) = (now, 0);
            }

            entry.LastSeen = now;
            if (++entry.Failures < threshold || entry.TrippedUntil > now)
            {
                return false;
            }

            entry.TrippedUntil = now + duration;
            return true;
        }
    }

    private bool TryClaimFullPrune(DateTimeOffset now)
    {
        long last = Interlocked.Read(ref _lastFullPruneTicks);
        return now.UtcTicks - last >= FullPruneInterval.Ticks
            && Interlocked.CompareExchange(ref _lastFullPruneTicks, now.UtcTicks, last) == last;
    }

    private void Prune(DateTimeOffset now)
    {
        foreach ((string key, Entry entry) in _entries)
        {
            if (now - entry.LastSeen > window && entry.TrippedUntil <= now && _entries.TryRemove(key, out _))
            {
                Interlocked.Decrement(ref _count);
            }
        }
    }

    private sealed class Entry(DateTimeOffset now)
    {
        public DateTimeOffset WindowStart { get; set; } = now;

        public DateTimeOffset LastSeen { get; set; } = now;

        public int Failures { get; set; }

        public DateTimeOffset TrippedUntil { get; set; }
    }
}
