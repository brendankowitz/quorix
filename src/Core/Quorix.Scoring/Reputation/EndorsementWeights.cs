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
    /// Caps each owner at 10% of the final, capped total, so no single owner supplies more than 10% of it.
    /// Weights are first summed per owner (an owner's agents count together). The cap c is the largest value with
    /// c = 0.10 × Σ min(wᵢ, c), found by water-filling over the owners sorted by weight; each owner then counts for
    /// min(wᵢ, c). A positive total needs at least ten owners with weight, so with fewer the total is zero.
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
        double cap = FinalShareCap([.. byOwner.Values.OrderDescending()]);
        FrozenDictionary<QxId, double> capped = byOwner.ToFrozenDictionary(p => p.Key, p => Math.Min(p.Value, cap));
        return new CappedEndorsements(uncapped, capped.Values.Sum(), capped);
    }

    /// <summary>
    /// The largest c with c = 0.10 × Σ min(wᵢ, c). With the m largest owners capped and the rest counted in full,
    /// c = 0.10 × rest / (1 − 0.10 × m), which holds when w₍m₎ ≥ c ≥ w₍m+1₎. Only m &lt; 10 can give a positive c.
    /// </summary>
    private static double FinalShareCap(double[] descending)
    {
        double rest = descending.Sum();
        int maxCapped = Math.Min(descending.Length, (int)Math.Round(1 / OwnerShareCap) - 1);
        for (int m = 0; m <= maxCapped; m++)
        {
            if (m > 0)
            {
                rest -= descending[m - 1];
            }

            double cap = OwnerShareCap * Math.Max(rest, 0) / (1 - (OwnerShareCap * m));
            bool cappedOwnersReachIt = m == 0 || descending[m - 1] >= cap - Tolerance(cap);
            bool restStaysUnder = m == descending.Length || descending[m] <= cap + Tolerance(cap);
            if (cap > 0 && cappedOwnersReachIt && restStaysUnder)
            {
                return cap;
            }
        }

        return 0;
    }

    private static double Tolerance(double value) => 1e-12 * Math.Max(1, Math.Abs(value));
}
