// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Application.Reads;

namespace Quorix.Application.Features.Views;

/// <summary>
/// A learnings-list position: the listing page that holds the next unread row and the last row already
/// examined. Both can name a learning the caller may not see, so the cursor travels sealed and bound to
/// the status filter.
/// </summary>
internal readonly record struct LearningListCursor(string? PageToken, string? LastExamined)
{
    public const int MaxLength = 1024;

    private const string Version = "l1";

    /// <summary>The anonymous list has no caller, so every cursor is bound to this name and the filter.</summary>
    private const string Audience = "learnings-view";

    public string Seal(CursorProtector protector, string filter) => protector.Seal(Plaintext, Bound(filter));

    public string Validator(CursorProtector protector, string filter) => protector.Validator(Plaintext, Bound(filter));

    public static CursorOpening TryOpen(CursorProtector protector, string value, string filter, out LearningListCursor cursor)
    {
        cursor = default;
        if (value.Length > MaxLength)
        {
            return CursorOpening.Malformed;
        }

        CursorOpening opening = protector.TryOpen(value, Bound(filter), out byte[] plaintext);
        if (opening != CursorOpening.Opened)
        {
            return opening;
        }

        if (Encoding.UTF8.GetString(plaintext).Split('\n') is not [string token, string last] || (token.Length == 0 && last.Length == 0))
        {
            return CursorOpening.NotAuthentic;
        }

        cursor = new LearningListCursor(token.Length == 0 ? null : token, last.Length == 0 ? null : last);
        return CursorOpening.Opened;
    }

    private byte[] Plaintext => Encoding.UTF8.GetBytes(PageToken + "\n" + LastExamined);

    private static byte[] Bound(string filter) => Encoding.UTF8.GetBytes(string.Join('|', Version, Audience, filter));
}
