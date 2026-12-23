// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// A position in the enforcement ledger: the row to go on after, as its whole place, because two rows may share a
/// listing ID. <paramref name="PageToken"/> is set only when a page could name no row at all; it is a storage position
/// in the range that <paramref name="After"/> begins. Either can tell of a row the caller may not see, so the cursor
/// travels sealed, bound to the week it was made in.
/// </summary>
internal readonly record struct EnforcementCursor(EnforcementListPlace? After, string? PageToken)
{
    private const string Prefix = "enforcement-view|e1|";

    public string Seal(CursorProtector protector, string filter) => protector.Seal(Plaintext, Bound(filter));

    public string Validator(CursorProtector protector, string filter) => protector.Validator(Plaintext, Bound(filter));

    /// <summary>Opens a cursor sealed for <paramref name="filter"/>. False when it is anything else.</summary>
    public static bool TryOpen(CursorProtector protector, string value, string filter, out EnforcementCursor cursor)
    {
        cursor = default;
        if (value.Length > ListCursor.MaxLength
            || protector.TryOpen(value, Bound(filter), out byte[] plaintext) != CursorOpening.Opened
            || Encoding.UTF8.GetString(plaintext).Split('\n') is not [string id, string tiebreak, string token]
            || (id.Length == 0 && token.Length == 0))
        {
            return false;
        }

        EnforcementListPlace? after = null;
        if (id.Length > 0)
        {
            if (!QxId.TryParse(id, out QxId listingId) || !ulong.TryParse(tiebreak, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong parsed))
            {
                return false;
            }

            after = new EnforcementListPlace(listingId, parsed);
        }

        cursor = new EnforcementCursor(after, token.Length == 0 ? null : token);
        return true;
    }

    // The tiebreak has a fixed width, so the length of a cursor says nothing about it.
    private byte[] Plaintext => Encoding.UTF8.GetBytes(string.Join('\n', After?.ListingId.ToString(), After?.Tiebreak.ToString("X16", CultureInfo.InvariantCulture), PageToken));

    private static byte[] Bound(string filter) => Encoding.UTF8.GetBytes(Prefix + filter);
}
