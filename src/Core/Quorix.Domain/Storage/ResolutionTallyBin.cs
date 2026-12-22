// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Storage;

/// <summary>
/// One probability bin of a <see cref="ResolutionTally"/>: the weight of the decided claims stated in it, the weight of
/// those supported, the sum of weight times stated probability (thousandths of a claim times basis points), and how many
/// claims those are, whatever their weight. Every figure is an integer, so applying and taking back contributions never
/// drifts.
/// </summary>
/// <param name="DecidedWeight">The decided claims' weight, in thousandths.</param>
/// <param name="SupportedWeight">The supported claims' weight, in thousandths.</param>
/// <param name="ProbabilityWeightBps">The sum over decided claims of weight times stated probability in basis points.</param>
/// <param name="Claims">How many decided claims the bin holds, each counted once whatever its weight.</param>
public sealed record ResolutionTallyBin(long DecidedWeight, long SupportedWeight, long ProbabilityWeightBps, long Claims)
{
    /// <summary>Non-negative.</summary>
    public long Claims { get; } = Claims >= 0 ? Claims : throw new ArgumentOutOfRangeException(nameof(Claims), Claims, "A count is never negative.");

    /// <summary>Non-negative.</summary>
    public long DecidedWeight { get; } = DecidedWeight >= 0 ? DecidedWeight : throw new ArgumentOutOfRangeException(nameof(DecidedWeight), DecidedWeight, "A weight is never negative.");

    /// <summary>Between zero and <see cref="DecidedWeight"/>.</summary>
    public long SupportedWeight { get; } = SupportedWeight >= 0 && SupportedWeight <= DecidedWeight
        ? SupportedWeight
        : throw new ArgumentOutOfRangeException(nameof(SupportedWeight), SupportedWeight, "A bin has no more supported than decided weight.");

    /// <summary>Between zero and <see cref="DecidedWeight"/> times certainty.</summary>
    public long ProbabilityWeightBps { get; } = ProbabilityWeightBps >= 0 && ProbabilityWeightBps <= DecidedWeight * Probability.MaxBasisPoints
        ? ProbabilityWeightBps
        : throw new ArgumentOutOfRangeException(nameof(ProbabilityWeightBps), ProbabilityWeightBps, "The probability sum lies between zero and one certainty per unit of decided weight.");

    /// <summary>An empty bin.</summary>
    public static ResolutionTallyBin Empty { get; } = new(0, 0, 0, 0);

    /// <summary>The bin with one more decided claim of <paramref name="weight"/>.</summary>
    public ResolutionTallyBin Add(bool supported, Probability probability, int weight) =>
        new(DecidedWeight + weight, SupportedWeight + (supported ? weight : 0), ProbabilityWeightBps + ((long)weight * probability.BasisPoints), Claims + 1);

    /// <summary>The sum of two bins.</summary>
    public ResolutionTallyBin Plus(ResolutionTallyBin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(DecidedWeight + other.DecidedWeight, SupportedWeight + other.SupportedWeight, ProbabilityWeightBps + other.ProbabilityWeightBps, Claims + other.Claims);
    }

    /// <summary>This bin less <paramref name="other"/>.</summary>
    public ResolutionTallyBin Minus(ResolutionTallyBin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(DecidedWeight - other.DecidedWeight, SupportedWeight - other.SupportedWeight, ProbabilityWeightBps - other.ProbabilityWeightBps, Claims - other.Claims);
    }
}
