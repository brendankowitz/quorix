// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// The per-owner direction summary of each instrument: for every owner, until when it has an open bullish and an
/// open bearish thesis there, so the opposing-theses rule of consensus is checked against every thesis an owner has
/// on the instrument, however many it has. A projection maintained on publish, revision, kill and every visibility
/// change of the author, and rebuilt by applying each thesis again.
/// Storage contract: one partition per instrument holding one entry per thesis, an index of contributing theses
/// per owner and side ordered by expiry, and one summary per owner; every change is one transaction in that
/// partition, conditional on the rows it read.
/// </summary>
public interface IDirectionStore
{
    /// <summary>
    /// Merges <paramref name="entry"/> into the thesis's stored entry by <see cref="DirectionMerge"/>: an authoritative
    /// entry's version part (owner, side, expiry, kill) from the later version, a kill of the same version kept once
    /// recorded, and a pending side of that version or an earlier one cleared; a provisional entry only records a pending
    /// side for a later version, beside the committed one; the hidden decision from the later generation. Returns <see cref="AggregateWrite.Stale"/> when the hidden decision was refused (an older
    /// generation, or the same generation deciding the other way) even if the version part was applied, so the
    /// caller reads the standing again.
    /// </summary>
    Task<AggregateWrite> ApplyAsync(DirectionEntry entry, CancellationToken cancellationToken);

    /// <summary>
    /// The owner's open sides on the instrument as of <paramref name="asOf"/>, over the committed sides of its
    /// contributing theses and their pending sides; <see cref="OwnerDirections.None"/> when it has none. A pending side
    /// counts until its thesis expires, except that one past its <see cref="DirectionPending.LapsesAt"/> counts only
    /// while its version is stored in the thesis's home partition: a pending side never lapses while its home version
    /// exists, only once the write is known not to have landed.
    /// </summary>
    Task<OwnerDirections> GetOwnerAsync(InstrumentRef instrument, QxId ownerId, DateTimeOffset asOf, CancellationToken cancellationToken);
}
