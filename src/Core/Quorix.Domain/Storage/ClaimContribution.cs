// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Storage;

/// <summary>
/// What one resolved claim contributes to a track-record tally: the verdict it counts as, the probability it was
/// stated at, and its weight in thousandths (<see cref="FullWeight"/> is one whole claim). The tallies keep one
/// contribution per claim and apply the difference when it changes, so a contribution can be taken back exactly,
/// as when a later verdict of a higher verification level replaces an earlier one with another verdict or weight.
/// Every claim counts with <see cref="FullWeight"/> today.
/// </summary>
public sealed record ClaimContribution
{
    /// <summary>The weight of one whole claim, in thousandths.</summary>
    public const int FullWeight = 1000;

    /// <exception cref="ArgumentException"><paramref name="verdict"/> is pending or undefined.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weight"/> is outside 0 to <see cref="FullWeight"/>.</exception>
    public ClaimContribution(Verdict verdict, Probability probability, int weight)
    {
        if (verdict is not (Verdict.Supported or Verdict.Rejected or Verdict.Inconclusive))
        {
            throw new ArgumentException("Only a final verdict contributes to a track record.", nameof(verdict));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(weight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, FullWeight);
        Verdict = verdict;
        Probability = probability;
        Weight = weight;
    }

    /// <summary>A whole claim's contribution: every verdict's today.</summary>
    public static ClaimContribution Full(Verdict verdict, Probability probability) => new(verdict, probability, FullWeight);

    /// <summary>The final verdict counted.</summary>
    public Verdict Verdict { get; }

    /// <summary>The probability the claim was stated at.</summary>
    public Probability Probability { get; }

    /// <summary>The weight, in thousandths of a claim.</summary>
    public int Weight { get; }
}
