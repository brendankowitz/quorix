// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Exponential decay of old results, with a 180-day half-life.</summary>
public static class Decay
{
    /// <summary>The half-life.</summary>
    public static readonly TimeSpan HalfLife = TimeSpan.FromDays(180);

    /// <summary>0.5^(age / 180 days): 1 for a result from now (or the future), 0.5 after 180 days.</summary>
    public static double Weight(TimeSpan age) =>
        age <= TimeSpan.Zero ? 1.0 : Math.Pow(0.5, age / HalfLife);

    /// <summary>The decay-weighted mean of values observed at different times; 0 when there are none.</summary>
    public static double WeightedMean(IEnumerable<(double Value, DateTimeOffset At)> values, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(values);
        double sum = 0;
        double weights = 0;
        foreach ((double value, DateTimeOffset at) in values)
        {
            double weight = Weight(asOf - at);
            sum += value * weight;
            weights += weight;
        }

        return weights == 0 ? 0 : sum / weights;
    }
}
