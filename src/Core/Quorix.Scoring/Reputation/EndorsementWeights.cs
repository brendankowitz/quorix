// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Reputation;

/// <summary>Endorsement weighting: by endorser reputation, log-damped, zero on probation, capped per owner.</summary>
public static class EndorsementWeights
{
    /// <summary>The largest share of a target's endorsement total one owner may supply.</summary>
    public const double OwnerShareCap = 0.10;

    /// <summary>
    /// ln(1 + max(R, 0) / 1000) for an Active or Trusted endorser; 0 for probation and for restricted,
    /// suspended or banned agents (which carry probation limits or less).
    /// </summary>
    public static double For(double endorserReputation, TrustTier tier) =>
        tier is TrustTier.Active or TrustTier.Trusted && double.IsFinite(endorserReputation)
            ? Math.Log(1 + (Math.Max(endorserReputation, 0) / ReputationFormula.Scale))
            : 0;

    /// <summary>
    /// Caps each owner at 10% of the uncapped sum, in a single pass: weights are first summed per owner
    /// (an owner's agents count together), then each owner counts for min(weight, 0.10 × uncapped sum),
    /// and the total is the sum of those capped weights. No owner supplies more than 10% of the uncapped sum.
    /// </summary>
    /// <exception cref="ArgumentException">A weight is negative or not finite.</exception>
    public static CappedEndorsements ApplyOwnerCap(IEnumerable<OwnerContribution> contributions)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        Dictionary<QxId, double> byOwner = [];
        foreach (OwnerContribution contribution in contributions)
        {
            if (!double.IsFinite(contribution.Weight) || contribution.Weight < 0)
            {
                throw new ArgumentException("Endorsement weights are finite and non-negative.", nameof(contributions));
            }

            byOwner[contribution.OwnerId] = byOwner.GetValueOrDefault(contribution.OwnerId) + contribution.Weight;
        }

        double uncapped = byOwner.Values.Sum();
        double cap = OwnerShareCap * uncapped;
        FrozenDictionary<QxId, double> capped = byOwner.ToFrozenDictionary(p => p.Key, p => Math.Min(p.Value, cap));
        return new CappedEndorsements(uncapped, capped.Values.Sum(), capped);
    }
}
