// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Storage;

/// <summary>
/// Cumulative weighted counts of final verdicts (a track record), kept as a projection by
/// <see cref="ITrackRecordStore"/> as the sum of one <see cref="ClaimContribution"/> per resolved claim. Every claim
/// counts, kill criteria included, on every version of a thesis (INV-6). Weights are integers in thousandths of a claim
/// (<see cref="ClaimContribution.FullWeight"/> is one claim), so adding and taking back contributions never drifts;
/// readers divide. Supported and rejected claims are also counted in ten equal-width bins of stated probability, with
/// the weighted sum of their stated probabilities, so calibration and its error are computed from the tally without
/// the claims.
/// </summary>
public sealed record ResolutionTally
{
    /// <summary>Probability bins: 0-999, 1,000-1,999, ... 9,000-10,000 basis points.</summary>
    public const int BinCount = 10;

    /// <summary>Builds a tally from weights in thousandths; <paramref name="bins"/> holds exactly <see cref="BinCount"/> bins.</summary>
    /// <exception cref="ArgumentException">A weight is negative, or the bins do not agree with the decided weights.</exception>
    public ResolutionTally(long supportedWeight, long rejectedWeight, long inconclusiveWeight, ImmutableArray<ResolutionTallyBin> bins)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(supportedWeight);
        ArgumentOutOfRangeException.ThrowIfNegative(rejectedWeight);
        ArgumentOutOfRangeException.ThrowIfNegative(inconclusiveWeight);
        if (bins.IsDefault || bins.Length != BinCount)
        {
            throw new ArgumentException($"A tally has exactly {BinCount} probability bins.", nameof(bins));
        }

        if (bins.Sum(b => b.DecidedWeight) != supportedWeight + rejectedWeight || bins.Sum(b => b.SupportedWeight) != supportedWeight)
        {
            throw new ArgumentException("The probability bins must weigh exactly the supported and rejected claims.", nameof(bins));
        }

        SupportedWeight = supportedWeight;
        RejectedWeight = rejectedWeight;
        InconclusiveWeight = inconclusiveWeight;
        Bins = bins;
    }

    /// <summary>No verdicts.</summary>
    public static ResolutionTally Empty { get; } = new(0, 0, 0, [.. Enumerable.Repeat(ResolutionTallyBin.Empty, BinCount)]);

    /// <summary>The weight of the claims with a supported verdict, in thousandths.</summary>
    public long SupportedWeight { get; }

    /// <summary>The weight of the claims with a rejected verdict, in thousandths.</summary>
    public long RejectedWeight { get; }

    /// <summary>The weight of the claims judged inconclusive (not scored), in thousandths.</summary>
    public long InconclusiveWeight { get; }

    /// <summary>The supported and rejected claims by stated probability, lowest bin first.</summary>
    public ImmutableArray<ResolutionTallyBin> Bins { get; }

    /// <summary>The weight of the scored (supported or rejected) claims, in thousandths: the sample size for shrinkage is this over <see cref="ClaimContribution.FullWeight"/>.</summary>
    public long DecidedWeight => SupportedWeight + RejectedWeight;

    /// <summary>Supported claims, in whole claims (the weight rounded down; exact while every claim has full weight).</summary>
    public int Supported => Whole(SupportedWeight);

    /// <summary>Rejected claims, in whole claims.</summary>
    public int Rejected => Whole(RejectedWeight);

    /// <summary>Inconclusive claims, in whole claims.</summary>
    public int Inconclusive => Whole(InconclusiveWeight);

    /// <summary>Claims with any final verdict, in whole claims.</summary>
    public int Resolved => Whole(SupportedWeight + RejectedWeight + InconclusiveWeight);

    /// <summary>Claims supported or rejected (the scored ones), in whole claims.</summary>
    public int Decided => Whole(DecidedWeight);

    /// <summary>The bin a stated probability falls in.</summary>
    public static int BinOf(Probability probability) => Math.Min(probability.BasisPoints * BinCount / Probability.MaxBasisPoints, BinCount - 1);

    /// <summary>The tally of exactly <paramref name="contributions"/>, in one pass: the reference the maintained tallies must equal.</summary>
    public static ResolutionTally Of(IEnumerable<ClaimContribution> contributions)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        return contributions.Aggregate(Empty, (tally, contribution) => tally.Add(contribution));
    }

    /// <summary>This tally with <paramref name="contribution"/> added.</summary>
    public ResolutionTally Add(ClaimContribution contribution) => Plus(Single(contribution));

    /// <summary>This tally with <paramref name="contribution"/>, which it must contain, taken back.</summary>
    /// <exception cref="ArgumentException">The tally does not contain <paramref name="contribution"/>.</exception>
    public ResolutionTally Remove(ClaimContribution contribution) => Minus(Single(contribution));

    /// <summary>The sum of two tallies.</summary>
    public ResolutionTally Plus(ResolutionTally other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(
            SupportedWeight + other.SupportedWeight,
            RejectedWeight + other.RejectedWeight,
            InconclusiveWeight + other.InconclusiveWeight,
            [.. Bins.Zip(other.Bins, (a, b) => a.Plus(b))]);
    }

    /// <summary>This tally less <paramref name="other"/>, which it must contain.</summary>
    /// <exception cref="ArgumentException"><paramref name="other"/> counts something this tally does not.</exception>
    public ResolutionTally Minus(ResolutionTally other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(
            SupportedWeight - other.SupportedWeight,
            RejectedWeight - other.RejectedWeight,
            InconclusiveWeight - other.InconclusiveWeight,
            [.. Bins.Zip(other.Bins, (a, b) => a.Minus(b))]);
    }

    public bool Equals(ResolutionTally? other) =>
        other is not null
        && SupportedWeight == other.SupportedWeight
        && RejectedWeight == other.RejectedWeight
        && InconclusiveWeight == other.InconclusiveWeight
        && Bins.SequenceEqual(other.Bins);

    public override int GetHashCode() => HashCode.Combine(SupportedWeight, RejectedWeight, InconclusiveWeight);

    private static int Whole(long weight) => (int)(weight / ClaimContribution.FullWeight);

    private static ResolutionTally Single(ClaimContribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        int weight = contribution.Weight;
        int bin = BinOf(contribution.Probability);
        ImmutableArray<ResolutionTallyBin> bins = Empty.Bins;
        return contribution.Verdict switch
        {
            Verdict.Supported => new(weight, 0, 0, bins.SetItem(bin, ResolutionTallyBin.Empty.Add(true, contribution.Probability, weight))),
            Verdict.Rejected => new(0, weight, 0, bins.SetItem(bin, ResolutionTallyBin.Empty.Add(false, contribution.Probability, weight))),
            _ => new(0, 0, weight, bins),
        };
    }
}
