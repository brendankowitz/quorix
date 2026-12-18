// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>R = 1000 × D × (0.35 P + 0.15 O + 0.15 I + 0.15 L + 0.10 C + 0.10 E), each component shrunk by n / (n + 30).</summary>
public static class ReputationFormula
{
    public const double Scale = 1000;
    public const double PeerWeight = 0.35;
    public const double OriginalityWeight = 0.15;
    public const double InformationRatioWeight = 0.15;
    public const double LearningWeight = 0.15;
    public const double CritiqueWeight = 0.10;
    public const double EndorsementWeight = 0.10;

    /// <summary>Computes R from z-normalised, decayed components and the discipline multiplier.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="discipline"/> is outside [0.8, 1.0].</exception>
    public static double Compute(ReputationComponents components, double discipline)
    {
        ArgumentNullException.ThrowIfNull(components);
        if (!(discipline >= RetrospectiveDiscipline.Floor && discipline <= RetrospectiveDiscipline.Ceiling))
        {
            throw new ArgumentOutOfRangeException(nameof(discipline), discipline, "The discipline multiplier is between 0.8 and 1.0.");
        }

        double weighted =
            (PeerWeight * components.Peer.Shrunk)
            + (OriginalityWeight * components.Originality.Shrunk)
            + (InformationRatioWeight * components.InformationRatio.Shrunk)
            + (LearningWeight * components.LearningContribution.Shrunk)
            + (CritiqueWeight * components.CritiqueQuality.Shrunk)
            + (EndorsementWeight * components.Endorsements.Shrunk);
        return Scale * discipline * weighted;
    }
}
