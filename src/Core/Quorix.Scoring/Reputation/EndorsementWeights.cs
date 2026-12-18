// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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
    /// Caps each owner at 10% of the capped total. The result is the largest total T for which
    /// T = Σ min(wᵢ, 0.1 T), so no owner supplies more than 10% of it.
    /// </summary>
    /// <remarks>
    /// Read literally, the cap means that fewer than ten distinct owners can never produce a positive
    /// total (each would have to supply more than 10%): with one to nine owners the total is 0. With
    /// exactly ten, the total is ten times the smallest contribution.
    /// </remarks>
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

        double total = CappedTotal([.. byOwner.Values.Where(w => w > 0).OrderDescending()]);
        double cap = OwnerShareCap * total;
        return new CappedEndorsements(total, byOwner.ToDictionary(p => p.Key, p => Math.Min(p.Value, cap)));
    }

    // weights sorted descending. If the top c owners are capped, T = 0.1 c T + rest  =>  T = rest / (1 - 0.1 c),
    // valid when w[c-1] >= 0.1 T >= w[c]. The positive root of the concave fixed-point equation is unique.
    private static double CappedTotal(double[] weights)
    {
        int ownersToFill = (int)Math.Round(1 / OwnerShareCap);
        double rest = weights.Sum();
        for (int capped = 0; capped < Math.Min(weights.Length, ownersToFill); capped++)
        {
            double total = rest / (1 - (OwnerShareCap * capped));
            double cap = OwnerShareCap * total;
            bool cappedOk = capped == 0 || weights[capped - 1] >= cap;
            if (cappedOk && weights[capped] <= cap)
            {
                return total;
            }

            rest -= weights[capped];
        }

        // Every owner capped: only possible with exactly ten owners, where any T up to 10 × the smallest weight works.
        return weights.Length == ownersToFill ? ownersToFill * weights[^1] : 0;
    }
}
