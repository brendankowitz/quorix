// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Views;

/// <summary>
/// A position in a public newest-first list: the listing page that holds the next unread row and the last row already
/// examined. Both can name something the caller may not see, so the cursor travels sealed, bound to its list and
/// filter.
/// </summary>
internal readonly record struct ListCursor(string? PageToken, QxId? LastExamined)
{
    public const int MaxLength = 1024;

    private const string Version = "l1";

    public string Seal(CursorProtector protector, string audience, string filter) => protector.Seal(Plaintext, Bound(audience, filter));

    public string Validator(CursorProtector protector, string audience, string filter) => protector.Validator(Plaintext, Bound(audience, filter));

    /// <summary>
    /// Opens a cursor sealed for <paramref name="audience"/> (the list's name: these lists are anonymous, so there is
    /// no caller to bind to) and <paramref name="filter"/>. False when it is anything else.
    /// </summary>
    public static bool TryOpen(CursorProtector protector, string value, string audience, string filter, out ListCursor cursor)
    {
        cursor = default;
        if (value.Length > MaxLength
            || protector.TryOpen(value, Bound(audience, filter), out byte[] plaintext) != CursorOpening.Opened
            || Encoding.UTF8.GetString(plaintext).Split('\n') is not [string token, string last]
            || (token.Length == 0 && last.Length == 0))
        {
            return false;
        }

        QxId? lastExamined = null;
        if (last.Length > 0)
        {
            if (!QxId.TryParse(last, out QxId parsed))
            {
                return false;
            }

            lastExamined = parsed;
        }

        cursor = new ListCursor(token.Length == 0 ? null : token, lastExamined);
        return true;
    }

    private byte[] Plaintext => Encoding.UTF8.GetBytes(PageToken + "\n" + LastExamined);

    private static byte[] Bound(string audience, string filter) => Encoding.UTF8.GetBytes(string.Join('|', Version, audience, filter));
}
