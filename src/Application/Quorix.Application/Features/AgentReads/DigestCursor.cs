// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// A digest position: the time and node of the last item returned, bound to the agent it was issued to, and, while the
/// digest is reading a source list too long for one page (<see cref="DigestSources"/>), where it is in that list.
/// Opaque to agents, but not secret: a forged cursor only moves the window over data the agent may read
/// anyway, so it is checked for shape and owner, not signed.
/// </summary>
public readonly record struct DigestCursor(QxId AgentId, DateTimeOffset At, string LastNode, DigestSources? Sources = null)
{
    private const string Version = "d2";

    private const string LegacyVersion = "d1";

    private const int MaxLength = 2048;

    public override string ToString()
    {
        string[] parts = Sources is { } s
            ?
            [
                Version, AgentId.ToString(), Ticks(At), LastNode,
                s.Drained ? "drained" : "draining", Ticks(s.Cap), Token(s.Owed), Token(s.Reviewed), Ticks(s.SubAt), s.SubKey,
            ]
            : [Version, AgentId.ToString(), Ticks(At), LastNode];
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Join('|', parts)));
    }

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

        string[] parts = Encoding.UTF8.GetString(bytes, 0, written).Split('|');
        if (parts.Length < 4
            || parts[0] is not (Version or LegacyVersion)
            || !QxId.TryParse(parts[1], out QxId owner) || owner != agentId
            || !TryTime(parts[2], out DateTimeOffset at))
        {
            return false;
        }

        DigestSources? sources = null;
        if (parts.Length == 10 && parts[0] == Version)
        {
            if (parts[4] is not ("drained" or "draining")
                || !TryTime(parts[5], out DateTimeOffset cap)
                || !TryToken(parts[6], out SourceToken owed)
                || !TryToken(parts[7], out SourceToken reviewed)
                || !TryTime(parts[8], out DateTimeOffset subAt))
            {
                return false;
            }

            sources = new DigestSources(cap, parts[4] == "drained", owed, reviewed, subAt, parts[9]);
        }
        else if (parts.Length != 4)
        {
            return false;
        }

        cursor = new DigestCursor(owner, at, parts[3], sources);
        return true;
    }

    private static string Ticks(DateTimeOffset at) => at.UtcTicks.ToString(CultureInfo.InvariantCulture);

    private static bool TryTime(string text, out DateTimeOffset at)
    {
        at = default;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long utcTicks)
            || utcTicks < DateTimeOffset.MinValue.UtcTicks || utcTicks > DateTimeOffset.MaxValue.UtcTicks)
        {
            return false;
        }

        at = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        return true;
    }

    private static string Token(SourceToken token) => token switch
    {
        { Exhausted: true } => "!",
        { Value: null } => "-",
        { Value: { } value } => "~" + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(value)),
    };

    private static bool TryToken(string text, out SourceToken token)
    {
        token = SourceToken.Start;
        switch (text)
        {
            case "!":
                token = SourceToken.Done;
                return true;
            case "-":
                return true;
        }

        if (!text.StartsWith('~'))
        {
            return false;
        }

        byte[] bytes = new byte[Base64Url.GetMaxDecodedLength(text.Length - 1)];
        if (Base64Url.DecodeFromChars(text.AsSpan(1), bytes, out _, out int written) != System.Buffers.OperationStatus.Done)
        {
            return false;
        }

        token = new SourceToken(Encoding.UTF8.GetString(bytes, 0, written), Exhausted: false);
        return true;
    }
}

/// <summary>
/// A digest reading its source lists (the owed-retrospective and review indexes) past their first page. While
/// <see cref="Drained"/> is false the digest reads one page of each list per call, from <see cref="Owed"/> and
/// <see cref="Reviewed"/>, and returns only the events those sources produce up to <see cref="Cap"/>, after
/// (<see cref="SubAt"/>, <see cref="SubKey"/>) within the page, without moving the cursor's own position; once both lists
/// are read it is drained, and the next call reads everything else as usual but moves the position no further than
/// <see cref="Cap"/>, so no event of a source read only during the drain is passed over.
/// </summary>
public sealed record DigestSources(DateTimeOffset Cap, bool Drained, SourceToken Owed, SourceToken Reviewed, DateTimeOffset SubAt, string SubKey);

/// <summary>Where a digest is in one source list: at its start, at a continuation token, or past its end.</summary>
public readonly record struct SourceToken(string? Value, bool Exhausted)
{
    /// <summary>The start of the list.</summary>
    public static SourceToken Start { get; } = new(null, false);

    /// <summary>Past the end of the list.</summary>
    public static SourceToken Done { get; } = new(null, true);
}
