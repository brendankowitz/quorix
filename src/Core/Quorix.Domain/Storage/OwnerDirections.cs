// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// One owner's open directional theses on one instrument, by side: the latest expiry among the theses that
/// contribute (<see cref="DirectionEntry.Contributes"/>), null when none does. Quarantined theses count, as the
/// opposing-theses rule requires.
/// </summary>
/// <param name="BullUntil">Until when the owner has an open bullish thesis.</param>
/// <param name="BearUntil">Until when the owner has an open bearish thesis.</param>
public sealed record OwnerDirections(DateTimeOffset? BullUntil, DateTimeOffset? BearUntil)
{
    /// <summary>No open directional thesis.</summary>
    public static OwnerDirections None { get; } = new(null, null);

    /// <summary>True when the owner has an open thesis on each side at <paramref name="now"/>.</summary>
    public bool BothSidesAt(DateTimeOffset now) => BullUntil > now && BearUntil > now;
}
