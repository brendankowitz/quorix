// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Aggregates;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Computes an instrument's consensus with the opposing-theses rule checked against every visible open directional
/// thesis, quarantined ones included, however many the instrument has. A read lists the newest
/// <see cref="PublicTheses.MaxListed"/> theses; when the instrument has more, the owners whose theses could count are
/// looked up in the per-owner direction summary (<see cref="IDirectionStore"/>), which holds each owner's latest open
/// expiry per side over all its shown, unkilled theses there. One lookup per such owner, at most
/// <see cref="PublicTheses.MaxListed"/>; none when the listing is complete, where the listing itself decides as before.
/// Until the thesis aggregates rebuild has completed the summary (<see cref="AggregateFamily.Directions"/>) a cut
/// listing withholds the consensus, the rule before the summary existed, since the summary may miss older theses.
/// </summary>
public sealed class ConsensusReader(PublicTheses theses, IDirectionStore directions, AggregateReadiness readiness)
{
    /// <summary>The consensus over <paramref name="inputs"/>, the listed theses on <paramref name="instrument"/>.</summary>
    public async Task<ConsensusSnapshot> ComputeAsync(
        InstrumentRef instrument, IReadOnlyList<ConsensusInput> inputs, bool aboveLiquidityFloor, DateTimeOffset now, int windowDays, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        HashSet<QxId> bothSides = [];
        if (theses.IsCut(instrument) && !await readiness.IsReadyAsync(AggregateFamily.Directions, cancellationToken))
        {
            return ConsensusMath.Compute(inputs, aboveLiquidityFloor, now, windowDays, bothSides, withheld: true);
        }

        if (theses.IsCut(instrument))
        {
            foreach (QxId owner in ConsensusMath.CandidateOwners(inputs, aboveLiquidityFloor, now, windowDays))
            {
                // The summary's sides, joined with the listed ones, decide only whether the owner is excluded: the
                // summary includes sides announced for versions still being stored (DirectionEntry.Pending), which may
                // exclude an owner but never count one, since only listed theses are counted.
                OwnerDirections summary = await directions.GetOwnerAsync(instrument, owner, cancellationToken);
                HashSet<Direction> sides = [.. inputs.Where(t => t.Open && t.Thesis.OwnerId == owner)
                    .Select(t => ThesisFacts.DirectionOf(t.Thesis.Action)).OfType<Direction>()];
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
                    bothSides.Add(owner);
                }
            }
        }

        return ConsensusMath.Compute(inputs, aboveLiquidityFloor, now, windowDays, bothSides);
    }
}
