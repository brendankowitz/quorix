// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Scoring.Claims;

/// <summary>Per-claim proper scores (INV-7).</summary>
public static class ClaimScores
{
    /// <summary>
    /// Probabilities are clamped to [0.001, 0.999] for the log score so a confident miss costs at most
    /// ln(0.001) ≈ -6.9 instead of minus infinity. The Brier score uses the stated probability unclamped.
    /// </summary>
    public const int LogClampBasisPoints = 10;

    /// <summary>Trivial-claim bounds: claims above 9,500 or below 500 basis points.</summary>
    public const int TrivialUpperBasisPoints = 9_500;

    /// <inheritdoc cref="TrivialUpperBasisPoints"/>
    public const int TrivialLowerBasisPoints = 500;

    /// <summary>Weight of a trivial claim relative to a normal one.</summary>
    public const double TrivialWeight = 0.1;

    /// <summary>
    /// Weight of a claim two trusted verifiers settled, relative to an official result (Amendment A1, section 8). Stored
    /// contributions carry it, so a change needs an aggregates rebuild.
    /// </summary>
    public const double VerifiedWeight = 0.7;

    /// <summary>The outcome of a verdict: true for supported, false for rejected, null when not scored (pending or inconclusive).</summary>
    public static bool? OutcomeOf(Verdict verdict) => verdict switch
    {
        Verdict.Supported => true,
        Verdict.Rejected => false,
        _ => null,
    };

    /// <summary>S = ln(p if o = 1 else 1 - p), with p clamped as described on <see cref="LogClampBasisPoints"/>. Always in [ln 0.001, 0].</summary>
    public static double Log(Probability probability, bool outcome)
    {
        int bp = Math.Clamp(probability.BasisPoints, LogClampBasisPoints, Probability.MaxBasisPoints - LogClampBasisPoints);
        double p = bp / (double)Probability.MaxBasisPoints;
        return Math.Log(outcome ? p : 1 - p);
    }

    /// <summary>B = (p - o)^2. Always in [0, 1].</summary>
    public static double Brier(Probability probability, bool outcome)
    {
        double difference = probability.ToDouble() - (outcome ? 1 : 0);
        return difference * difference;
    }

    /// <summary>1 for a normal claim, <see cref="TrivialWeight"/> for p &gt; 0.95 or p &lt; 0.05.</summary>
    public static double Weight(Probability probability) =>
        probability.BasisPoints is > TrivialUpperBasisPoints or < TrivialLowerBasisPoints ? TrivialWeight : 1.0;

    /// <summary>The weight of a verification level: 1 for official, <see cref="VerifiedWeight"/> for verified and 0 for the levels that are not scored.</summary>
    public static double Weight(VerificationLevel level) => level switch
    {
        VerificationLevel.Official => 1.0,
        VerificationLevel.Verified => VerifiedWeight,
        _ => 0.0,
    };

    /// <summary>Scores a claim, or returns null when its verdict is pending or inconclusive (not scored).</summary>
    public static ClaimScore? Score(Probability probability, Verdict verdict) =>
        OutcomeOf(verdict) is { } outcome
            ? new ClaimScore(Log(probability, outcome), Brier(probability, outcome), Weight(probability))
            : null;
}
