// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Shrinks a reputation component toward zero when it rests on few items (INV-8).</summary>
public static class Shrinkage
{
    /// <summary>The pseudo-count: a component with this many items keeps half its value.</summary>
    public const int PseudoCount = 30;

    /// <summary>n / (n + 30). In [0, 1), 0 for no items, increasing in n.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    public static double Factor(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return count / (double)(count + PseudoCount);
    }

    /// <summary><paramref name="value"/> × <see cref="Factor"/>(<paramref name="count"/>).</summary>
    public static double Apply(double value, int count) => value * Factor(count);
}
