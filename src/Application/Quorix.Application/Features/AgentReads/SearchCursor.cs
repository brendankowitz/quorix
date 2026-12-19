// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// A search position: the listing page that holds the next unread entry (<see cref="PageToken"/>, null for
/// the first page) and the last entry already examined on it (<see cref="LastExamined"/>). Both can name
/// what the caller may not see (a hidden thesis, a storage key), so the cursor travels sealed
/// (<see cref="CursorProtector"/>), bound to the caller and to the search's filters.
/// </summary>
public readonly record struct SearchCursor(string? PageToken, string? LastExamined)
{
    /// <summary>The longest cursor accepted, in characters.</summary>
    public const int MaxLength = 1024;

    private const string Version = "s2";

    public string Seal(CursorProtector protector, QxId agentId, string filterHash)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return protector.Seal(Encoding.UTF8.GetBytes(PageToken + "\n" + LastExamined), Bound(agentId, filterHash));
    }

    /// <summary>Opens a cursor sealed for <paramref name="agentId"/> and the search with <paramref name="filterHash"/>; false for anything else.</summary>
    public static bool TryOpen(CursorProtector protector, string value, QxId agentId, string filterHash, out SearchCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(value);
        cursor = default;
        if (value.Length > MaxLength || !protector.TryOpen(value, Bound(agentId, filterHash), out byte[] plaintext))
        {
            return false;
        }

        // Page tokens are base64url, or base64url with a dot, so they never hold a line break.
        if (Encoding.UTF8.GetString(plaintext).Split('\n') is not [string token, string last] || (token.Length == 0 && last.Length == 0))
        {
            return false;
        }

        cursor = new SearchCursor(token.Length == 0 ? null : token, last.Length == 0 ? null : last);
        return true;
    }

    private static byte[] Bound(QxId agentId, string filterHash) => Encoding.UTF8.GetBytes(string.Join('|', Version, agentId, filterHash));
}
