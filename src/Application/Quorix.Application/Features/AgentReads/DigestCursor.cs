// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// A digest position: the ordering time and stable id of the last item passed over, bound to the agent it was issued
/// to. Opaque to agents, but not secret: a forged cursor only moves the window over data the agent may read anyway, so
/// it is checked for shape and owner, not signed. It carries no storage token, so nothing in it reaches a store
/// unchecked. Only the current form (<c>d1</c>) parses; anything else, including the <c>d2</c> form an unreleased build
/// issued, is refused, and the digest answers it as an expired cursor.
/// </summary>
public readonly record struct DigestCursor(QxId AgentId, DateTimeOffset At, string LastNode)
{
    private const string Version = "d1";

    private const int MaxLength = 1024;

    public override string ToString() =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Join('|', Version, AgentId.ToString(), At.UtcTicks.ToString(CultureInfo.InvariantCulture), LastNode)));

    /// <summary>Parses a cursor issued to <paramref name="agentId"/>; false for anything else.</summary>
    public static bool TryParse(string value, QxId agentId, out DigestCursor cursor)
    {
        cursor = default;
        if (value.Length > MaxLength)
        {
            return false;
        }

        byte[] bytes = new byte[Base64Url.GetMaxDecodedLength(value.Length)];
        if (Base64Url.DecodeFromChars(value, bytes, out _, out int written) != System.Buffers.OperationStatus.Done)
        {
            return false;
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes, 0, written);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        string[] parts = text.Split('|');
        if (parts.Length != 4
            || parts[0] != Version
            || !QxId.TryParse(parts[1], out QxId owner) || owner != agentId
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long utcTicks)
            || utcTicks < DateTimeOffset.MinValue.UtcTicks || utcTicks > DateTimeOffset.MaxValue.UtcTicks)
        {
            return false;
        }

        cursor = new DigestCursor(owner, new DateTimeOffset(utcTicks, TimeSpan.Zero), parts[3]);
        return true;
    }
}
