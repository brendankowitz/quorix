// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace Quorix.Domain.Network;

/// <summary>
/// An IP network a network sanction or an abuse counter applies to, in canonical form: the base address
/// with host bits cleared. IPv6 is aggregated to at most a /64 (one customer site is usually a /64, and a
/// single IPv6 address is free to change), so a longer IPv6 prefix is widened to its /64. IPv4-mapped IPv6
/// addresses are treated as IPv4.
/// </summary>
public readonly record struct NetworkPrefix
{
    /// <summary>The longest IPv6 prefix kept; longer ones are widened to this.</summary>
    public const int MaxIPv6PrefixLength = 64;

    private NetworkPrefix(IPNetwork network) => Network = network;

    /// <summary>The network, with host bits cleared.</summary>
    public IPNetwork Network { get; }

    /// <summary>The prefix length in bits.</summary>
    public int PrefixLength => Network.PrefixLength;

    /// <summary>True for an IPv6 network.</summary>
    public bool IsIPv6 => Network.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6;

    /// <summary>The network of one client address: its /32 for IPv4, its /64 for IPv6.</summary>
    public static NetworkPrefix ForAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress normalised = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return Create(normalised, normalised.AddressFamily == AddressFamily.InterNetwork ? 32 : MaxIPv6PrefixLength);
    }

    /// <summary>Parses CIDR notation (<c>203.0.113.0/24</c>, <c>2001:db8::/48</c>) or a bare address; false for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out NetworkPrefix result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(s) || s.Length > 64)
        {
            return false;
        }

        if (!s.Contains('/', StringComparison.Ordinal))
        {
            if (!IPAddress.TryParse(s, out IPAddress? address) || address.ScopeId != 0)
            {
                return false;
            }

            result = ForAddress(address);
            return true;
        }

        if (!IPNetwork.TryParse(s, out IPNetwork parsed))
        {
            // IPNetwork.TryParse refuses set host bits; accept them and clear them below.
            int slash = s.IndexOf('/', StringComparison.Ordinal);
            if (!IPAddress.TryParse(s.AsSpan(0, slash), out IPAddress? baseAddress)
                || baseAddress.ScopeId != 0
                || !int.TryParse(s.AsSpan(slash + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int length)
                || length > (baseAddress.AddressFamily == AddressFamily.InterNetwork ? 32 : 128))
            {
                return false;
            }

            result = Create(baseAddress, length);
            return true;
        }

        result = Create(parsed.BaseAddress, parsed.PrefixLength);
        return true;
    }

    /// <summary>Parses CIDR notation or a bare address.</summary>
    /// <exception cref="FormatException">The text is not an IP network.</exception>
    public static NetworkPrefix Parse(string s) =>
        TryParse(s, out NetworkPrefix result) ? result : throw new FormatException("Give an IP network in CIDR notation, for example 203.0.113.0/24 or 2001:db8::/48.");

    /// <summary>True when <paramref name="address"/> is inside this network (IPv4-mapped IPv6 matches IPv4).</summary>
    public bool Contains(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress normalised = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return normalised.AddressFamily == Network.BaseAddress.AddressFamily && Network.Contains(normalised);
    }

    /// <summary>CIDR notation of the canonical network, for example <c>203.0.113.0/24</c>.</summary>
    public override string ToString() => Network.ToString();

    private static NetworkPrefix Create(IPAddress address, int length)
    {
        IPAddress normalised = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        bool ipv6 = normalised.AddressFamily == AddressFamily.InterNetworkV6;
        int kept = ipv6 ? Math.Min(length, MaxIPv6PrefixLength) : length;
        byte[] bytes = normalised.GetAddressBytes();
        for (int bit = kept; bit < bytes.Length * 8; bit++)
        {
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        }

        return new NetworkPrefix(new IPNetwork(new IPAddress(bytes), kept));
    }
}
