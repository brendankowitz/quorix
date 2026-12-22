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
/// <remarks>
/// Two kinds of figure, for two kinds of reader. Scores, rates and intervals use the weights (<c>*Weight</c>), unrounded:
/// a trivial claim counts a tenth there (INV-7). Counts of claims (<see cref="Supported"/>, <see cref="Decided"/>,
/// <see cref="Resolved"/> and each bin's <see cref="ResolutionTallyBin.Claims"/>) count every claim once, whatever its
/// weight: how many claims an agent has had decided, for the trust tier and for display.
/// </remarks>
public sealed record ResolutionTally
{
    /// <summary>Probability bins: 0-999, 1,000-1,999, ... 9,000-10,000 basis points.</summary>
    public const int BinCount = 10;

    /// <summary>
    /// Builds a tally from weights in thousandths and counts of claims; <paramref name="bins"/> holds exactly
    /// <see cref="BinCount"/> bins.
    /// </summary>
    /// <exception cref="ArgumentException">A weight or count is negative, or the bins do not agree with the decided weights and counts.</exception>
    public ResolutionTally(
        long supportedWeight,
        long rejectedWeight,
        long inconclusiveWeight,
        long supportedClaims,
        long rejectedClaims,
        long inconclusiveClaims,
        ImmutableArray<ResolutionTallyBin> bins)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(supportedWeight);
        ArgumentOutOfRangeException.ThrowIfNegative(rejectedWeight);
        ArgumentOutOfRangeException.ThrowIfNegative(inconclusiveWeight);
        ArgumentOutOfRangeException.ThrowIfNegative(supportedClaims);
        ArgumentOutOfRangeException.ThrowIfNegative(rejectedClaims);
        ArgumentOutOfRangeException.ThrowIfNegative(inconclusiveClaims);
        if (bins.IsDefault || bins.Length != BinCount)
        {
            throw new ArgumentException($"A tally has exactly {BinCount} probability bins.", nameof(bins));
        }

        if (bins.Sum(b => b.DecidedWeight) != supportedWeight + rejectedWeight || bins.Sum(b => b.SupportedWeight) != supportedWeight)
        {
            throw new ArgumentException("The probability bins must weigh exactly the supported and rejected claims.", nameof(bins));
        }

        if (bins.Sum(b => b.Claims) != supportedClaims + rejectedClaims)
        {
            throw new ArgumentException("The probability bins must hold exactly the supported and rejected claims.", nameof(bins));
        }

        SupportedWeight = supportedWeight;
        RejectedWeight = rejectedWeight;
        InconclusiveWeight = inconclusiveWeight;
        SupportedClaims = supportedClaims;
        RejectedClaims = rejectedClaims;
        InconclusiveClaims = inconclusiveClaims;
        Bins = bins;
    }

    /// <summary>No verdicts.</summary>
    public static ResolutionTally Empty { get; } = new(0, 0, 0, 0, 0, 0, [.. Enumerable.Repeat(ResolutionTallyBin.Empty, BinCount)]);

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

    /// <summary>How many claims were supported, each counted once whatever its weight.</summary>
    public long SupportedClaims { get; }

    /// <summary>How many claims were rejected, each counted once.</summary>
    public long RejectedClaims { get; }

    /// <summary>How many claims were judged inconclusive, each counted once.</summary>
    public long InconclusiveClaims { get; }

    /// <summary>Supported claims, counted once each (<see cref="SupportedClaims"/>).</summary>
    public int Supported => Count(SupportedClaims);

    /// <summary>Rejected claims, counted once each.</summary>
    public int Rejected => Count(RejectedClaims);

    /// <summary>Inconclusive claims, counted once each.</summary>
    public int Inconclusive => Count(InconclusiveClaims);

    /// <summary>Claims with any final verdict, counted once each.</summary>
    public int Resolved => Count(SupportedClaims + RejectedClaims + InconclusiveClaims);

    /// <summary>Claims supported or rejected (the scored ones), counted once each: the trust tier's count of decided claims.</summary>
    public int Decided => Count(SupportedClaims + RejectedClaims);

    /// <summary>The scored claims' supported share, by weight and unrounded; null when nothing is scored.</summary>
    public double? HitRate => DecidedWeight == 0 ? null : SupportedWeight / (double)DecidedWeight;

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
            SupportedClaims + other.SupportedClaims,
            RejectedClaims + other.RejectedClaims,
            InconclusiveClaims + other.InconclusiveClaims,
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
            SupportedClaims - other.SupportedClaims,
            RejectedClaims - other.RejectedClaims,
            InconclusiveClaims - other.InconclusiveClaims,
            [.. Bins.Zip(other.Bins, (a, b) => a.Minus(b))]);
    }

    public bool Equals(ResolutionTally? other) =>
        other is not null
        && SupportedWeight == other.SupportedWeight
        && RejectedWeight == other.RejectedWeight
        && InconclusiveWeight == other.InconclusiveWeight
        && SupportedClaims == other.SupportedClaims
        && RejectedClaims == other.RejectedClaims
        && InconclusiveClaims == other.InconclusiveClaims
        && Bins.SequenceEqual(other.Bins);

    public override int GetHashCode() => HashCode.Combine(SupportedWeight, RejectedWeight, InconclusiveWeight);

    private static int Count(long claims) => (int)Math.Min(claims, int.MaxValue);

    private static ResolutionTally Single(ClaimContribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        int weight = contribution.Weight;
        int bin = BinOf(contribution.Probability);
        ImmutableArray<ResolutionTallyBin> bins = Empty.Bins;
        return contribution.Verdict switch
        {
            Verdict.Supported => new(weight, 0, 0, 1, 0, 0, bins.SetItem(bin, ResolutionTallyBin.Empty.Add(true, contribution.Probability, weight))),
            Verdict.Rejected => new(0, weight, 0, 0, 1, 0, bins.SetItem(bin, ResolutionTallyBin.Empty.Add(false, contribution.Probability, weight))),
            _ => new(0, 0, weight, 0, 0, 1, bins),
        };
    }
}
