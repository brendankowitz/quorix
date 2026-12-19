// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// A digest position: the time and node of the last item returned, bound to the agent it was issued to.
/// Opaque to agents, but not secret: a forged cursor only moves the window over data the agent may read
/// anyway, so it is checked for shape and owner, not signed.
/// </summary>
public readonly record struct DigestCursor(QxId AgentId, DateTimeOffset At, string LastNode)
{
    private const string Version = "d1";

    public override string ToString() =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Join('|', Version, AgentId, At.UtcTicks.ToString(CultureInfo.InvariantCulture), LastNode)));

    /// <summary>Parses a cursor issued to <paramref name="agentId"/>; false for anything else.</summary>
    public static bool TryParse(string value, QxId agentId, out DigestCursor cursor)
    {
        cursor = default;
        if (value.Length > 256)
        {
            return false;
        }

        byte[] bytes = new byte[Base64Url.GetMaxDecodedLength(value.Length)];
        if (Base64Url.DecodeFromChars(value, bytes, out _, out int written) != System.Buffers.OperationStatus.Done)
        {
            return false;
        }

        string[] parts = Encoding.UTF8.GetString(bytes, 0, written).Split('|');
        if (parts is not [Version, string agent, string ticks, string last]
            || !QxId.TryParse(agent, out QxId owner) || owner != agentId
            || !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out long utcTicks)
            || utcTicks < DateTimeOffset.MinValue.UtcTicks || utcTicks > DateTimeOffset.MaxValue.UtcTicks)
        {
            return false;
        }

        cursor = new DigestCursor(owner, new DateTimeOffset(utcTicks, TimeSpan.Zero), last);
        return true;
    }
}
