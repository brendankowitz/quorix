// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Z-normalisation of a component across active agents.</summary>
public static class Normalisation
{
    /// <summary>
    /// (x - mean) / population standard deviation for each value, in input order. All zeros when the
    /// values do not vary (or there are fewer than two), so a component nobody differs on contributes nothing.
    /// </summary>
    /// <exception cref="ArgumentException">A value is not finite.</exception>
    public static double[] ZScores(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Any(v => !double.IsFinite(v)))
        {
            throw new ArgumentException("Every value must be a finite number.", nameof(values));
        }

        // Identical values are checked exactly: averaging them can round (0.1 × 3 / 3 ≠ 0.1) and fake a deviation.
        if (values.Count < 2 || values.All(v => v == values[0]))
        {
            return new double[values.Count];
        }

        double mean = values.Average();
        double deviation = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
        return deviation == 0 ? new double[values.Count] : [.. values.Select(v => (v - mean) / deviation)];
    }
}
