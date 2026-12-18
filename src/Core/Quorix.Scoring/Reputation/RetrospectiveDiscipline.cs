// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>The retrospective-discipline multiplier D (INV-8).</summary>
public static class RetrospectiveDiscipline
{
    /// <summary>D for an agent that files no retrospective on time.</summary>
    public const double Floor = 0.8;

    /// <summary>D for an agent that files every retrospective on time.</summary>
    public const double Ceiling = 1.0;

    /// <summary>
    /// 0.8 + 0.2 × (on-time share). An agent that has owed no retrospective yet gets 1.0.
    /// Always in [0.8, 1.0].
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A count is negative or <paramref name="onTime"/> exceeds <paramref name="owed"/>.</exception>
    public static double Multiplier(int onTime, int owed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(onTime);
        ArgumentOutOfRangeException.ThrowIfNegative(owed);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(onTime, owed);
        return owed == 0 ? Ceiling : Floor + ((Ceiling - Floor) * onTime / owed);
    }
}
