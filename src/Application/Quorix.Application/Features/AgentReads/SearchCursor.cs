// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// A search position: the listing page that holds the next unread entry (<see cref="PageToken"/>, null for
/// the first page) and the last entry already examined on it (<see cref="LastExamined"/>). It is bound to the
/// agent and to the search's filters. Opaque to agents but not secret: a forged one only moves the walk over
/// entries the agent may read anyway, and every page re-applies the caller's visibility. The stores reject a
/// page token from another list.
/// </summary>
public readonly record struct SearchCursor(QxId AgentId, string FilterHash, string? PageToken, string? LastExamined)
{
    public const int MaxLength = 1024;

    private const string Version = "s1";

    public override string ToString() =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Join('|', Version, AgentId, FilterHash, PageToken ?? string.Empty, LastExamined ?? string.Empty)));

    /// <summary>Parses a cursor issued to <paramref name="agentId"/> for the search with <paramref name="filterHash"/>; false for anything else.</summary>
    public static bool TryParse(string value, QxId agentId, string filterHash, out SearchCursor cursor)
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

        // Page tokens are base64url or base64url with a dot, so they never contain the separator.
        if (Encoding.UTF8.GetString(bytes, 0, written).Split('|') is not [Version, string agent, string hash, string token, string last]
            || !QxId.TryParse(agent, out QxId owner) || owner != agentId
            || !string.Equals(hash, filterHash, StringComparison.Ordinal)
            || (token.Length == 0 && last.Length == 0))
        {
            return false;
        }

        cursor = new SearchCursor(owner, hash, token.Length == 0 ? null : token, last.Length == 0 ? null : last);
        return true;
    }
}
