// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Domain.Network;

namespace Quorix.Api.Abuse;

/// <summary>
/// Throttles, for a short while, a client network that keeps failing: bad tokens or signatures, refused
/// writes, rate-limit hits. Never blocks: an address is not proof of identity, and many people can share
/// one. Per replica and in memory only. Networks are keyed by an HMAC under a per-process random key, so
/// the counters hold no address and vanish on restart; idle entries are dropped after one window.
/// </summary>
public sealed class AutoThrottle(IOptions<AbuseOptions> options, TimeProvider timeProvider)
{
    /// <summary>Entries kept at most; beyond this, idle entries are pruned first and new networks are not tracked.</summary>
    public const int MaxEntries = 100_000;

    private readonly AutoThrottleOptions _options = options.Value.AutoThrottle;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _recorded;

    /// <summary>True when failures beyond the threshold were seen from <paramref name="address"/>'s network recently.</summary>
    public bool IsThrottled(IPAddress? address) =>
        address is not null && _entries.TryGetValue(Key(address), out Entry? entry) && entry.ThrottledUntil > timeProvider.GetUtcNow();

    /// <summary>Counts a failure; returns true when this failure started a throttle.</summary>
    public bool RecordFailure(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (Interlocked.Increment(ref _recorded) % 4096 == 0)
        {
            Prune(now);
        }

        if (_entries.Count >= MaxEntries)
        {
            Prune(now);
            if (_entries.Count >= MaxEntries)
            {
                return false;
            }
        }

        Entry entry = _entries.GetOrAdd(Key(address), _ => new Entry(now));
        lock (entry)
        {
            if (now - entry.WindowStart > _options.Window)
            {
                (entry.WindowStart, entry.Failures) = (now, 0);
            }

            entry.LastSeen = now;
            if (++entry.Failures < _options.Threshold || entry.ThrottledUntil > now)
            {
                return false;
            }

            entry.ThrottledUntil = now + _options.Duration;
            return true;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach ((string key, Entry entry) in _entries)
        {
            if (now - entry.LastSeen > _options.Window && entry.ThrottledUntil <= now)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    private string Key(IPAddress address) =>
        Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(NetworkPrefix.ForAddress(address).ToString())), 0, 16);

    private sealed class Entry(DateTimeOffset now)
    {
        public DateTimeOffset WindowStart { get; set; } = now;

        public DateTimeOffset LastSeen { get; set; } = now;

        public int Failures { get; set; }

        public DateTimeOffset ThrottledUntil { get; set; }
    }
}
