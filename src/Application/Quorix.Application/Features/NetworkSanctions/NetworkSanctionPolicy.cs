// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Quorix.Domain.Content;
using Quorix.Domain.Network;

namespace Quorix.Application.Features.NetworkSanctions;

/// <summary>
/// Limits on what a moderator may sanction. An address is never proof of identity (one address can be a
/// carrier NAT or a university), so sanctions are narrow, always expire and always name a reason.
/// </summary>
public static partial class NetworkSanctionPolicy
{
    /// <summary>The widest IPv4 network: a /16 (65,536 addresses).</summary>
    public const int MinIPv4PrefixLength = 16;

    /// <summary>The widest IPv6 network: a /32, a typical provider allocation.</summary>
    public const int MinIPv6PrefixLength = 32;

    /// <summary>The longest sanction; a lasting problem is reviewed again rather than left in place.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromDays(90);

    /// <summary>The shortest sanction.</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromMinutes(1);

    /// <summary>The pattern of a reason code, such as <c>abuse.credential_stuffing</c> without the underscore: lower-case letters, digits, dots and hyphens.</summary>
    public const string ReasonCodePattern = "^[a-z][a-z0-9.-]{0,63}$";

    internal static void ValidateReason(string? reasonCode, List<ValidationError> errors)
    {
        if (reasonCode is null || !ReasonCode().IsMatch(reasonCode))
        {
            errors.Add(new ValidationError("reason_code", "Give a reason code of 1-64 lower-case letters, digits, dots or hyphens, starting with a letter."));
        }
    }

    internal static void ValidateNetwork(NetworkPrefix network, List<ValidationError> errors)
    {
        int min = network.IsIPv6 ? MinIPv6PrefixLength : MinIPv4PrefixLength;
        if (network.Network.BaseAddress is null || network.PrefixLength < min)
        {
            errors.Add(new ValidationError("network", $"Narrow the network to /{min} or longer for {(network.IsIPv6 ? "IPv6" : "IPv4")}."));
        }
    }

    [GeneratedRegex(ReasonCodePattern, RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCode();
}
