// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using Quorix.Domain.Network;

namespace Quorix.Api.Abuse;

/// <summary>
/// The client's network for limits and sanctions: its IPv4 address, or its IPv6 /64 (one subscriber's
/// allocation, so rotating addresses inside it does not escape a limit). The address is the connection's
/// remote address after the forwarded-headers step, which trusts only the configured proxy hop.
/// </summary>
public static class ClientNetwork
{
    public static IPAddress? Address(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Connection.RemoteIpAddress is { } address && address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : context.Connection.RemoteIpAddress;
    }

    /// <summary>The partition key of the client's network; <c>unknown</c> when the connection has no address.</summary>
    public static string Key(HttpContext context) =>
        Address(context) is { } address ? NetworkPrefix.ForAddress(address).ToString() : "unknown";
}
