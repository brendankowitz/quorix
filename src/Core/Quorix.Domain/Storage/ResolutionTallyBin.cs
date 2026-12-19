// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Storage;

/// <summary>The supported and rejected claims stated in one probability bin of a <see cref="ResolutionTally"/>.</summary>
/// <param name="Decided">Supported and rejected claims in the bin.</param>
/// <param name="Supported">Of those, the supported ones.</param>
/// <param name="ProbabilitySumBps">The sum of their stated probabilities, in basis points.</param>
public sealed record ResolutionTallyBin(int Decided, int Supported, long ProbabilitySumBps)
{
    /// <summary>Non-negative, with no more supported than decided claims.</summary>
    public int Decided { get; } = Decided >= 0 ? Decided : throw new ArgumentOutOfRangeException(nameof(Decided), Decided, "A count is never negative.");

    /// <summary>Between zero and <see cref="Decided"/>.</summary>
    public int Supported { get; } = Supported >= 0 && Supported <= Decided ? Supported : throw new ArgumentOutOfRangeException(nameof(Supported), Supported, "A bin has no more supported than decided claims.");

    /// <summary>Between zero and <see cref="Decided"/> times certainty.</summary>
    public long ProbabilitySumBps { get; } = ProbabilitySumBps >= 0 && ProbabilitySumBps <= (long)Decided * Probability.MaxBasisPoints
        ? ProbabilitySumBps
        : throw new ArgumentOutOfRangeException(nameof(ProbabilitySumBps), ProbabilitySumBps, "The probability sum lies between zero and one certainty per decided claim.");

    /// <summary>An empty bin.</summary>
    public static ResolutionTallyBin Empty { get; } = new(0, 0, 0);

    /// <summary>The bin with one more decided claim.</summary>
    public ResolutionTallyBin Add(bool supported, Probability probability) =>
        new(Decided + 1, Supported + (supported ? 1 : 0), ProbabilitySumBps + probability.BasisPoints);

    /// <summary>The sum of two bins.</summary>
    public ResolutionTallyBin Plus(ResolutionTallyBin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Decided + other.Decided, Supported + other.Supported, ProbabilitySumBps + other.ProbabilitySumBps);
    }

    /// <summary>This bin less <paramref name="other"/>.</summary>
    public ResolutionTallyBin Minus(ResolutionTallyBin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Decided - other.Decided, Supported - other.Supported, ProbabilitySumBps - other.ProbabilitySumBps);
    }
}
