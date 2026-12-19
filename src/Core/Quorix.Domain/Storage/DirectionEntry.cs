// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// What the per-owner direction summary (<see cref="IDirectionStore"/>) records of one thesis: its latest stored
/// version's owner, side and expiry, whether a kill criterion of that version was met, and whether its author is hidden
/// from readers, as decided at the author's visibility <paramref name="Generation"/>; and, apart from those, the side of
/// later versions announced before their home writes (<see cref="Pending"/>). The version part and the visibility part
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
    /// (<see cref="DirectionMerge"/>): its version part becomes one of the stored entry's <see cref="Pending"/> sides, never its
    /// committed one, and its <see cref="ExpiresAt"/> is how long that side is kept if the write is abandoned. Never
    /// true on a stored entry.
    /// </summary>
    public bool Provisional { get; init; }

    /// <summary>
    /// On a <see cref="Provisional"/> entry, when its side lapses if its version is never stored; its
    /// <see cref="ExpiresAt"/> is the version's own expiry, the longest the side is kept. Ignored on any other entry.
    /// </summary>
    public DateTimeOffset LapsesAt { get; init; }

    /// <summary>
    /// The sides announced for versions later than <see cref="Version"/> and not reconciled yet, one per announced
    /// version, owner and side (competing requests can announce different sides for one version, and every one is
    /// kept): each only adds a side to the owner's summary, so it can exclude an owner from a consensus but never count
    /// one. Dropped when that version, or a later one, is reconciled from storage; ignored once its
    /// <see cref="DirectionPending.Until"/> has passed, or once its <see cref="DirectionPending.LapsesAt"/> has passed
    /// and its version is not stored (the write was refused or abandoned). A pending side whose version is stored never
    /// lapses before the thesis expires.
    /// </summary>
    public DirectionPendingSides Pending { get; init; } = DirectionPendingSides.None;

    /// <summary>True when the thesis puts its owner on <see cref="Side"/> while it has not expired.</summary>
    public bool Contributes => Side != MarketSide.None && !Hidden && !Killed;

    /// <summary>The pending sides that add a side to their owner's summary while they have not lapsed.</summary>
    public IEnumerable<DirectionPending> ContributingPending => Hidden ? [] : Pending.Where(p => p.Side != MarketSide.None);
}

/// <summary>A side announced for a version before its home write (<see cref="DirectionEntry.Pending"/>).</summary>
/// <param name="Version">The announced version.</param>
/// <param name="OwnerId">The owner of its author.</param>
/// <param name="Side">Its direction.</param>
/// <param name="Until">When the announced version expires: the side is never kept past it.</param>
/// <param name="LapsesAt">
/// When the side lapses if the version is not stored by then (the write was refused or abandoned); while the version is
/// stored it is kept until <paramref name="Until"/>, however late its reconcile.
/// </param>
public sealed record DirectionPending(int Version, QxId OwnerId, MarketSide Side, DateTimeOffset Until, DateTimeOffset LapsesAt);

/// <summary>
/// The pending sides of a thesis (<see cref="DirectionEntry.Pending"/>), compared by value, kept in one canonical
/// order (version, owner, side), at most one per announced version, owner and side.
/// </summary>
public sealed class DirectionPendingSides : IEquatable<DirectionPendingSides>, IReadOnlyList<DirectionPending>
{
    private readonly DirectionPending[] _items;

    private DirectionPendingSides(DirectionPending[] items) => _items = items;

    /// <summary>No pending side.</summary>
    public static DirectionPendingSides None { get; } = new([]);

    /// <summary>The count of pending sides.</summary>
    public int Count => _items.Length;

    /// <inheritdoc/>
    public DirectionPending this[int index] => _items[index];

    /// <summary>
    /// The sides of <paramref name="items"/>, one per version, owner and side: a side announced again keeps the later
    /// of its expiries and the later of its lapse times, so a retry renews it.
    /// </summary>
    public static DirectionPendingSides Of(IEnumerable<DirectionPending> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        DirectionPending[] merged =
        [
            .. items
                .GroupBy(p => (p.Version, p.OwnerId, p.Side))
                .Select(g => g.First() with { Until = g.Max(p => p.Until), LapsesAt = g.Max(p => p.LapsesAt) })
                .OrderBy(p => p.Version)
                .ThenBy(p => p.OwnerId.ToString(), StringComparer.Ordinal)
                .ThenBy(p => p.Side),
        ];
        return merged.Length == 0 ? None : new DirectionPendingSides(merged);
    }

    /// <summary>These sides with <paramref name="side"/> added, or renewed when it was announced before.</summary>
    public DirectionPendingSides With(DirectionPending side) => Of([.. _items, side]);

    /// <summary>The sides of versions after <paramref name="version"/>: what a reconcile of that version leaves.</summary>
    public DirectionPendingSides After(int version) => _items.All(p => p.Version > version) ? this : Of(_items.Where(p => p.Version > version));

    /// <inheritdoc/>
    public bool Equals(DirectionPendingSides? other) => other is not null && _items.AsSpan().SequenceEqual(other._items);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as DirectionPendingSides);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        foreach (DirectionPending item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }

    /// <inheritdoc/>
    public IEnumerator<DirectionPending> GetEnumerator() => ((IEnumerable<DirectionPending>)_items).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
