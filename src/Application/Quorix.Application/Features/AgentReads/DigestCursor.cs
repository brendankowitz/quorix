// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// A digest position: the ordering time and stable id of the last item passed over, bound to the agent it was issued
/// to, and, when a call read only empty pages of the retrospective log, the log's continuation token
/// (<see cref="LogToken"/>), so the next call resumes the log scan there rather than reading the same empty pages again.
/// Opaque to agents, but not secret: a forged cursor only moves the window over data the agent may read anyway, so it is
/// checked for shape and owner, not signed. The log token is checked by the store, which accepts only a token of the
/// agent's own log query; one it refuses restarts the log scan at the position. Only the current form (<c>d1</c>, four
/// fields, or five with a log token) parses; anything else, including the <c>d2</c> form an unreleased build issued, is
/// refused, and the digest answers it as an expired cursor.
/// </summary>
public readonly record struct DigestCursor(QxId AgentId, DateTimeOffset At, string LastNode)
{
    /// <summary>Where the retrospective log scan resumes, when the last call read only empty pages of it; else null.</summary>
    public string? LogToken { get; init; }

    private const string Version = "d1";

    private const int MaxLength = 1024;

    public override string ToString() =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(LogToken is null
            ? string.Join('|', Version, AgentId.ToString(), At.UtcTicks.ToString(CultureInfo.InvariantCulture), LastNode)
            : string.Join('|', Version, AgentId.ToString(), At.UtcTicks.ToString(CultureInfo.InvariantCulture), LastNode, Base64Url.EncodeToString(Encoding.UTF8.GetBytes(LogToken)))));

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
        string? logToken = null;
        if (parts.Length == 5)
        {
            if (parts[4].Length == 0 || !Base64Url.IsValid(parts[4]))
            {
                return false;
            }

            try
            {
                logToken = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(Base64Url.DecodeFromChars(parts[4]));
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        if (parts.Length is not (4 or 5)
            || parts[0] != Version
            || !QxId.TryParse(parts[1], out QxId owner) || owner != agentId
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long utcTicks)
            || utcTicks < DateTimeOffset.MinValue.UtcTicks || utcTicks > DateTimeOffset.MaxValue.UtcTicks)
        {
            return false;
        }

        cursor = new DigestCursor(owner, new DateTimeOffset(utcTicks, TimeSpan.Zero), parts[3]) { LogToken = logToken };
        return true;
    }
}
