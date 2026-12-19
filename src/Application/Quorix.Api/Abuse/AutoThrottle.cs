// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Sockets;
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
/// beside them. Never blocks: an address is not proof of identity.
/// <para>
/// Separately, bearer tokens that match no live token are counted per wider network (an IPv4 address or an
/// IPv6 /48, so a flood spread over many /64s still adds up). Once a network trips
/// <see cref="TokenFailureOptions"/>, <see cref="AreTokensDistrusted"/> is true: its unknown tokens are
/// refused without a storage read, and its requests lose the credentialed budget.
/// </para>
/// Per replica and in memory only; networks are keyed by an HMAC under a per-process random key, so the
/// counters hold no address and vanish on restart. Idle entries are dropped after one window.
/// </summary>
public sealed class AutoThrottle
{
    /// <summary>Entries kept at most per counter; beyond this, idle entries are pruned first and new callers are not tracked.</summary>
    public const int MaxEntries = FailureCounter.MaxEntries;

    /// <summary>The IPv6 prefix length bearer-token failures are counted at.</summary>
    public const int TokenFailureIPv6PrefixLength = 48;

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly FailureCounter _callers;
    private readonly FailureCounter _tokenNetworks;

    public AutoThrottle(IOptions<AbuseOptions> options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        AutoThrottleOptions callers = options.Value.AutoThrottle;
        TokenFailureOptions tokens = options.Value.TokenFailures;
        _callers = new FailureCounter(callers.Threshold, callers.Window, callers.Duration, timeProvider);
        _tokenNetworks = new FailureCounter(tokens.Threshold, tokens.Window, tokens.Duration, timeProvider);
    }

    /// <summary>True when unauthenticated requests from <paramref name="address"/>'s network are throttled.</summary>
    public bool IsThrottled(IPAddress? address) => address is not null && _callers.IsTripped(NetworkKey(address));

    /// <summary>True when the agent's own requests are throttled.</summary>
    public bool IsThrottled(QxId agentId) => _callers.IsTripped(AgentKey(agentId));

    /// <summary>Counts an unauthenticated failure from a network; true when it started a throttle.</summary>
    public bool RecordFailure(IPAddress? address) => address is not null && _callers.Record(NetworkKey(address));

    /// <summary>Counts a failure by an authenticated agent; true when it started a throttle.</summary>
    public bool RecordFailure(QxId agentId) => _callers.Record(AgentKey(agentId));

    /// <summary>
    /// True when <paramref name="address"/>'s wider network sent too many unknown bearer tokens: only tokens
    /// this replica has already verified are accepted from it, and its requests get the anonymous budget.
    /// </summary>
    public bool AreTokensDistrusted(IPAddress? address) => address is not null && _tokenNetworks.IsTripped(TokenNetworkKey(address));

    /// <summary>Counts a bearer token that matched no live token; true when it tripped the network.</summary>
    public bool RecordTokenFailure(IPAddress? address) => address is not null && _tokenNetworks.Record(TokenNetworkKey(address));

    private string NetworkKey(IPAddress address) => "n:" + Mac(NetworkPrefix.ForAddress(address).ToString());

    private string TokenNetworkKey(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return "t:" + Mac(address.ToString());
        }

        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, TokenFailureIPv6PrefixLength / 8, bytes.Length - (TokenFailureIPv6PrefixLength / 8));
        return "t:" + Mac(new IPAddress(bytes) + "/" + TokenFailureIPv6PrefixLength);
    }

    private string Mac(string value) => Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(value)), 0, 16);

    private static string AgentKey(QxId agentId) => "a:" + agentId;
}
