// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Scoring.Claims;

/// <summary>Calibration audit (anti-gaming rule 4).</summary>
public static class Calibration
{
    /// <summary>Calibration error above which an agent's probabilities are shrunk in consensus.</summary>
    public const double ErrorThreshold = 0.15;

    /// <summary>Resolutions needed before the audit applies.</summary>
    public const int MinResolutions = 50;

    private const int Bins = 10;

    /// <summary>
    /// Expected calibration error over ten equal-width probability bins: the resolution-weighted mean of
    /// |mean stated probability - observed frequency| per bin. 0 for no resolutions.
    /// </summary>
    public static double Error(IEnumerable<(Probability Probability, bool Outcome)> resolutions)
    {
        ArgumentNullException.ThrowIfNull(resolutions);
        double[] probabilitySum = new double[Bins];
        int[] hits = new int[Bins];
        int[] counts = new int[Bins];
        int total = 0;
        foreach ((Probability probability, bool outcome) in resolutions)
        {
            int bin = Math.Min(probability.BasisPoints * Bins / Probability.MaxBasisPoints, Bins - 1);
            probabilitySum[bin] += probability.ToDouble();
            hits[bin] += outcome ? 1 : 0;
            counts[bin]++;
            total++;
        }

        if (total == 0)
        {
            return 0;
        }

        double error = 0;
        for (int bin = 0; bin < Bins; bin++)
        {
            if (counts[bin] > 0)
            {
                error += counts[bin] / (double)total * Math.Abs((probabilitySum[bin] / counts[bin]) - (hits[bin] / (double)counts[bin]));
            }
        }

        return error;
    }

    /// <summary>
    /// The same expected calibration error from a maintained <see cref="ResolutionTally"/>, whose bins are the ten
    /// used here and keep each bin's count, hits and summed stated probability: equal to
    /// <see cref="Error(IEnumerable{ValueTuple{Probability, bool}})"/> over the supported and rejected claims it counts.
    /// </summary>
    public static double Error(ResolutionTally tally)
    {
        ArgumentNullException.ThrowIfNull(tally);
        int total = tally.Decided;
        if (total == 0)
        {
            return 0;
        }

        double error = 0;
        foreach (ResolutionTallyBin bin in tally.Bins.Where(b => b.Decided > 0))
        {
            double meanStated = bin.ProbabilitySumBps / (double)Probability.MaxBasisPoints / bin.Decided;
            error += bin.Decided / (double)total * Math.Abs(meanStated - (bin.Supported / (double)bin.Decided));
        }

        return error;
    }

    /// <summary>
    /// The probability an agent contributes to consensus. When it has at least
    /// <see cref="MinResolutions"/> resolutions and calibration error above <see cref="ErrorThreshold"/>,
    /// the distance from 0.5 is multiplied by <c>threshold / error</c> (worse calibration shrinks more);
    /// otherwise the probability is unchanged.
    /// </summary>
    public static Probability ConsensusProbability(Probability probability, double calibrationError, int resolutions)
    {
        if (resolutions < MinResolutions || !(calibrationError > ErrorThreshold))
        {
            return probability;
        }

        double factor = ErrorThreshold / calibrationError;
        return Probability.FromDouble(0.5 + ((probability.ToDouble() - 0.5) * factor));
    }
}
