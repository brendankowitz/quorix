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
/// (<see cref="CursorProtector"/>), bound to the caller and to the search's filters. <see cref="GetNodes"/> seals the
/// position in a claim's reports the same way, bound to the claim.
/// </summary>
public readonly record struct SearchCursor(string? PageToken, string? LastExamined)
{
    /// <summary>The longest cursor accepted, in characters.</summary>
    public const int MaxLength = 1024;

    private const string Version = "s2";

    public string Seal(CursorProtector protector, QxId agentId, string filterHash)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return protector.Seal(Plaintext, Bound(agentId, filterHash));
    }

    /// <summary>The keyed, deterministic stand-in for <see cref="Seal"/>'s cursor, for the answer's ETag.</summary>
    public string Validator(CursorProtector protector, QxId agentId, string filterHash)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return protector.Validator(Plaintext, Bound(agentId, filterHash));
    }

    /// <summary>
    /// Opens a cursor sealed for <paramref name="agentId"/> and the search with <paramref name="filterHash"/>.
    /// Longer than <see cref="MaxLength"/> or not of the sealed format is <see cref="CursorOpening.Malformed"/>;
    /// of the format but not opening (another key, caller or search) is <see cref="CursorOpening.NotAuthentic"/>.
    /// </summary>
    public static CursorOpening TryOpen(CursorProtector protector, string value, QxId agentId, string filterHash, out SearchCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(value);
        cursor = default;
        if (value.Length > MaxLength)
        {
            return CursorOpening.Malformed;
        }

        CursorOpening opening = protector.TryOpen(value, Bound(agentId, filterHash), out byte[] plaintext);
        if (opening != CursorOpening.Opened)
        {
            return opening;
        }

        // Page tokens are base64url, or base64url with a dot, so they never hold a line break. A cursor that
        // opened was sealed by this server, so a plaintext of another shape is one this version cannot use.
        if (Encoding.UTF8.GetString(plaintext).Split('\n') is not [string token, string last] || (token.Length == 0 && last.Length == 0))
        {
            return CursorOpening.NotAuthentic;
        }

        cursor = new SearchCursor(token.Length == 0 ? null : token, last.Length == 0 ? null : last);
        return CursorOpening.Opened;
    }

    private byte[] Plaintext => Encoding.UTF8.GetBytes(PageToken + "\n" + LastExamined);

    private static byte[] Bound(QxId agentId, string filterHash) => Encoding.UTF8.GetBytes(string.Join('|', Version, agentId, filterHash));
}
