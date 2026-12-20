// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Computes an instrument's consensus with the opposing-theses rule checked against every visible open directional
/// thesis, quarantined ones included, however many the instrument has. A read lists the newest
/// <see cref="PublicTheses.MaxListed"/> theses; a listing that holds them all decides alone. When the listing was cut,
/// the owners whose listed theses could count, and whose listing does not already show both sides, are looked up in the
/// per-owner direction summary (<see cref="IDirectionStore"/>), which holds each owner's latest open expiry per side
/// over all its shown, unkilled theses there: one lookup per such owner, at most <see cref="PublicTheses.MaxListed"/>,
/// <see cref="MaxConcurrentLookups"/> at a time.
/// </summary>
public sealed class ConsensusReader(PublicTheses theses, IDirectionStore directions)
{
    /// <summary>Summary lookups in flight at once for one consensus.</summary>
    public const int MaxConcurrentLookups = 8;

    /// <summary>The consensus over <paramref name="inputs"/>, the listed theses on <paramref name="instrument"/>.</summary>
    public async Task<ConsensusSnapshot> ComputeAsync(
        InstrumentRef instrument, IReadOnlyList<ConsensusInput> inputs, bool aboveLiquidityFloor, DateTimeOffset now, int windowDays, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ConcurrentDictionary<QxId, bool> bothSides = new();
        if (!theses.IsCut(instrument))
        {
            return ConsensusMath.Compute(inputs, aboveLiquidityFloor, now, windowDays, new HashSet<QxId>());
        }

        // Owners the listing already shows on both sides are excluded without a lookup; ConsensusMath finds them itself.
        QxId[] lookups =
        [
            .. ConsensusMath.CandidateOwners(inputs, aboveLiquidityFloor, now, windowDays)
                .Where(owner => ListedSides(inputs, owner).Count < 2),
        ];
        await Parallel.ForEachAsync(
            lookups,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentLookups, CancellationToken = cancellationToken },
            async (owner, ct) =>
            {
                // The summary's sides, joined with the listed ones, decide only whether the owner is excluded; only
                // listed theses are counted.
                OwnerDirections summary = await directions.GetOwnerAsync(instrument, owner, ct);
                HashSet<Direction> sides = ListedSides(inputs, owner);
                if (summary.BullUntil > now)
                {
                    sides.Add(Direction.Bull);
                }

                if (summary.BearUntil > now)
                {
                    sides.Add(Direction.Bear);
                }

                if (sides.Count > 1)
                {
                    bothSides[owner] = true;
                }
            });

        return ConsensusMath.Compute(inputs, aboveLiquidityFloor, now, windowDays, bothSides.Keys.ToHashSet());
    }

    private static HashSet<Direction> ListedSides(IReadOnlyList<ConsensusInput> inputs, QxId owner) =>
        [.. inputs.Where(t => t.Open && t.Thesis.OwnerId == owner).Select(t => ThesisFacts.DirectionOf(t.Thesis.Action)).OfType<Direction>()];
}
