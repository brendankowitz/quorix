// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Storage;

/// <summary>
/// Cumulative counts of final verdicts (a track record), kept as a projection by <see cref="ITrackRecordStore"/>.
/// Every claim counts, kill criteria included, on every version of a thesis (INV-6). Supported and rejected claims
/// are also counted in ten equal-width bins of stated probability, with the sum of their stated probabilities in
/// basis points, so calibration and its error are computed from the tally without the claims.
/// </summary>
public sealed record ResolutionTally
{
    /// <summary>Probability bins: 0-999, 1,000-1,999, ... 9,000-10,000 basis points.</summary>
    public const int BinCount = 10;

    /// <summary>Builds a tally; <paramref name="bins"/> holds exactly <see cref="BinCount"/> bins.</summary>
    /// <exception cref="ArgumentException">A count is negative, or the bins do not agree with the decided counts.</exception>
    public ResolutionTally(int supported, int rejected, int inconclusive, ImmutableArray<ResolutionTallyBin> bins)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(supported);
        ArgumentOutOfRangeException.ThrowIfNegative(rejected);
        ArgumentOutOfRangeException.ThrowIfNegative(inconclusive);
        if (bins.IsDefault || bins.Length != BinCount)
        {
            throw new ArgumentException($"A tally has exactly {BinCount} probability bins.", nameof(bins));
        }

        if (bins.Sum(b => b.Decided) != supported + rejected || bins.Sum(b => b.Supported) != supported)
        {
            throw new ArgumentException("The probability bins must count exactly the supported and rejected claims.", nameof(bins));
        }

        Supported = supported;
        Rejected = rejected;
        Inconclusive = inconclusive;
        Bins = bins;
    }

    /// <summary>No verdicts.</summary>
    public static ResolutionTally Empty { get; } = new(0, 0, 0, [.. Enumerable.Repeat(ResolutionTallyBin.Empty, BinCount)]);

    /// <summary>Claims with a supported verdict.</summary>
    public int Supported { get; }

    /// <summary>Claims with a rejected verdict.</summary>
    public int Rejected { get; }

    /// <summary>Claims judged inconclusive (not scored).</summary>
    public int Inconclusive { get; }

    /// <summary>The supported and rejected claims by stated probability, lowest bin first.</summary>
    public ImmutableArray<ResolutionTallyBin> Bins { get; }

    /// <summary>Claims with any final verdict.</summary>
    public int Resolved => Supported + Rejected + Inconclusive;

    /// <summary>Claims supported or rejected: the scored ones.</summary>
    public int Decided => Supported + Rejected;

    /// <summary>The bin a stated probability falls in.</summary>
    public static int BinOf(Probability probability) => Math.Min(probability.BasisPoints * BinCount / Probability.MaxBasisPoints, BinCount - 1);

    /// <summary>This tally with one more final verdict on a claim stated at <paramref name="probability"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="verdict"/> is pending.</exception>
    public ResolutionTally Add(Verdict verdict, Probability probability) => verdict switch
    {
        Verdict.Supported => new(Supported + 1, Rejected, Inconclusive, Bins.SetItem(BinOf(probability), Bins[BinOf(probability)].Add(true, probability))),
        Verdict.Rejected => new(Supported, Rejected + 1, Inconclusive, Bins.SetItem(BinOf(probability), Bins[BinOf(probability)].Add(false, probability))),
        Verdict.Inconclusive => new(Supported, Rejected, Inconclusive + 1, Bins),
        _ => throw new ArgumentException("A pending verdict is not a resolution; tally only final verdicts.", nameof(verdict)),
    };

    /// <summary>The sum of two tallies.</summary>
    public ResolutionTally Plus(ResolutionTally other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Supported + other.Supported, Rejected + other.Rejected, Inconclusive + other.Inconclusive, [.. Bins.Zip(other.Bins, (a, b) => a.Plus(b))]);
    }

    /// <summary>This tally less <paramref name="other"/>, which it must contain.</summary>
    /// <exception cref="ArgumentException"><paramref name="other"/> counts something this tally does not.</exception>
    public ResolutionTally Minus(ResolutionTally other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Supported - other.Supported, Rejected - other.Rejected, Inconclusive - other.Inconclusive, [.. Bins.Zip(other.Bins, (a, b) => a.Minus(b))]);
    }

    public bool Equals(ResolutionTally? other) =>
        other is not null && Supported == other.Supported && Rejected == other.Rejected && Inconclusive == other.Inconclusive && Bins.SequenceEqual(other.Bins);

    public override int GetHashCode() => HashCode.Combine(Supported, Rejected, Inconclusive);
}
