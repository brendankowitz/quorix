// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// What the per-owner direction summary (<see cref="IDirectionStore"/>) records of one thesis: its latest reconciled
/// version's owner, side and expiry, whether that version is closed, and whether its author is hidden
/// from readers, as decided at the author's visibility <paramref name="Generation"/>. The version part and the
/// visibility part are merged separately, each keeping the newer of the stored and the sent one (<see cref="DirectionMerge"/>).
/// </summary>
/// <param name="Instrument">The thesis's instrument.</param>
/// <param name="ThesisId">The thesis.</param>
/// <param name="Version">The version the side, expiry, owner and closed state belong to.</param>
/// <param name="OwnerId">The owner of the version's author.</param>
/// <param name="Side">The version's direction.</param>
/// <param name="ExpiresAt">When the version expires.</param>
/// <param name="Closed">True when the author closed the version or a kill criterion of it has a supported official verdict; once true it stays, so a trusted verifiers' verdict, which an official one can replace, is left out.</param>
/// <param name="Hidden">True when the author may not be shown (banned, owner banned, unclaimed or missing).</param>
/// <param name="Generation">The author's visibility generation the hidden decision was read at.</param>
public sealed record DirectionEntry(
    InstrumentRef Instrument,
    QxId ThesisId,
    int Version,
    QxId OwnerId,
    MarketSide Side,
    DateTimeOffset ExpiresAt,
    bool Closed,
    bool Hidden,
    long Generation)
{
    /// <summary>True when the thesis puts its owner on <see cref="Side"/> while it has not expired.</summary>
    public bool Contributes => Side != MarketSide.None && !Hidden && !Closed;
}
