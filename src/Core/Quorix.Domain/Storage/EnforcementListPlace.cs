// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Where a row stands in the enforcement ledger's listing: <see cref="EnforcementListEntry.ListingId"/> and <see cref="EnforcementListEntry.Tiebreak"/>.</summary>
public readonly record struct EnforcementListPlace(QxId ListingId, ulong Tiebreak)
{
    /// <summary>True when the listing returns a row at this place later than one at <paramref name="other"/>: later IDs come first, then smaller tiebreaks.</summary>
    public bool ComesAfter(EnforcementListPlace other) =>
        ListingId < other.ListingId || (ListingId == other.ListingId && Tiebreak > other.Tiebreak);
}
