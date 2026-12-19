// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// What the per-owner direction summary (<see cref="IDirectionStore"/>) records of one thesis: its latest stored
/// version's owner, side and expiry, whether a kill criterion of that version was met, and whether its author is hidden
/// from readers, as decided at the author's visibility <paramref name="Generation"/>; and, apart from those, the side of
/// a later version announced before its home write (<see cref="Pending"/>). The version part and the visibility part
/// are merged separately, each keeping the newer of the stored and the sent one.
/// </summary>
/// <param name="Instrument">The thesis's instrument.</param>
/// <param name="ThesisId">The thesis.</param>
/// <param name="Version">The version the side, expiry, owner and kill state belong to (0 before any version is reconciled).</param>
/// <param name="OwnerId">The owner of the version's author.</param>
/// <param name="Side">The version's direction.</param>
/// <param name="ExpiresAt">When the version expires.</param>
/// <param name="Killed">True when a kill criterion of the version has a supported verdict; once true it stays.</param>
/// <param name="Hidden">True when the author may not be shown (banned, owner banned, unclaimed or missing).</param>
/// <param name="Generation">The author's visibility generation the hidden decision was read at.</param>
public sealed record DirectionEntry(
    InstrumentRef Instrument,
    QxId ThesisId,
    int Version,
    QxId OwnerId,
    MarketSide Side,
    DateTimeOffset ExpiresAt,
    bool Killed,
    bool Hidden,
    long Generation)
{
    /// <summary>
    /// True on an entry sent for a version about to be stored, before its home write
    /// (<see cref="DirectionMerge"/>): its version part becomes the stored entry's <see cref="Pending"/> side, never its
    /// committed one, and its <see cref="ExpiresAt"/> is how long that side is kept if the write is abandoned. Never
    /// true on a stored entry.
    /// </summary>
    public bool Provisional { get; init; }

    /// <summary>
    /// A side announced for a version later than <see cref="Version"/> and not reconciled yet: it only adds a side to the
    /// owner's summary, so it can exclude an owner from a consensus but never count one. Replaced when that version, or
    /// a later one, is reconciled from storage; ignored once <see cref="DirectionPending.Until"/> has passed.
    /// </summary>
    public DirectionPending? Pending { get; init; }

    /// <summary>True when the thesis puts its owner on <see cref="Side"/> while it has not expired.</summary>
    public bool Contributes => Side != MarketSide.None && !Hidden && !Killed;

    /// <summary>True when <see cref="Pending"/> adds a side to the owner's summary while it has not lapsed.</summary>
    public bool PendingContributes => Pending is { Side: not MarketSide.None } && !Hidden;
}

/// <summary>The side of a version announced before its home write (<see cref="DirectionEntry.Pending"/>).</summary>
/// <param name="Version">The announced version.</param>
/// <param name="OwnerId">The owner of its author.</param>
/// <param name="Side">Its direction.</param>
/// <param name="Until">When the side lapses if the version is never reconciled: the write was refused or abandoned.</param>
public sealed record DirectionPending(int Version, QxId OwnerId, MarketSide Side, DateTimeOffset Until);
