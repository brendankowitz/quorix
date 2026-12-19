// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;

namespace Quorix.Api.Abuse;

/// <summary>
/// Throttles, for a short while, a caller that keeps failing: bad tokens or signatures, refused writes,
/// rate-limit hits. Failures are counted per agent for authenticated requests and per client network for
/// the rest, and a network throttle applies only to unauthenticated requests: agents behind a shared egress
/// (carrier NAT, an office, a cloud region) keep their own limits however much anonymous traffic fails
/// beside them. Never blocks: an address is not proof of identity. Per replica and in memory only; networks
/// are keyed by an HMAC under a per-process random key, so the counters hold no address and vanish on
/// restart. Idle entries are dropped after one window.
/// </summary>
public sealed class AutoThrottle(IOptions<AbuseOptions> options, TimeProvider timeProvider)
{
    /// <summary>Entries kept at most; beyond this, idle entries are pruned first and new callers are not tracked.</summary>
    public const int MaxEntries = 100_000;

    private readonly AutoThrottleOptions _options = options.Value.AutoThrottle;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _recorded;

    // ConcurrentDictionary.Count takes every lock; this counter is kept beside it instead.
    private int _count;

    /// <summary>True when unauthenticated requests from <paramref name="address"/>'s network are throttled.</summary>
    public bool IsThrottled(IPAddress? address) => address is not null && IsThrottled(NetworkKey(address));

    /// <summary>True when the agent's own requests are throttled.</summary>
    public bool IsThrottled(QxId agentId) => IsThrottled(AgentKey(agentId));

    /// <summary>Counts an unauthenticated failure from a network; true when it started a throttle.</summary>
    public bool RecordFailure(IPAddress? address) => address is not null && Record(NetworkKey(address));

    /// <summary>Counts a failure by an authenticated agent; true when it started a throttle.</summary>
    public bool RecordFailure(QxId agentId) => Record(AgentKey(agentId));

    private bool IsThrottled(string key) =>
        _entries.TryGetValue(key, out Entry? entry) && entry.ThrottledUntil > timeProvider.GetUtcNow();

    private bool Record(string key)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (Interlocked.Increment(ref _recorded) % 4096 == 0)
        {
            Prune(now);
        }

        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            if (Volatile.Read(ref _count) >= MaxEntries)
            {
                Prune(now);
                if (Volatile.Read(ref _count) >= MaxEntries)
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
            if (now - entry.LastSeen > _options.Window && entry.ThrottledUntil <= now && _entries.TryRemove(key, out _))
            {
                Interlocked.Decrement(ref _count);
            }
        }
    }

    private string NetworkKey(IPAddress address) =>
        "n:" + Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(NetworkPrefix.ForAddress(address).ToString())), 0, 16);

    private static string AgentKey(QxId agentId) => "a:" + agentId;

    private sealed class Entry(DateTimeOffset now)
    {
        public DateTimeOffset WindowStart { get; set; } = now;

        public DateTimeOffset LastSeen { get; set; } = now;

        public int Failures { get; set; }

        public DateTimeOffset ThrottledUntil { get; set; }
    }
}
