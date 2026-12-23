// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Shrinks a reputation component toward zero when it rests on few items (INV-8).</summary>
public static class Shrinkage
{
    /// <summary>The pseudo-count: a component with this many items keeps half its value.</summary>
    public const int PseudoCount = 30;

    /// <summary>n / (n + 30), where n is a count, or for claims the sum of their weights. In [0, 1), 0 for no items, increasing in n.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or not finite.</exception>
    public static double Factor(double count)
    {
        if (!double.IsFinite(count) || count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "A count is finite and not negative.");
        }

        return count / (count + PseudoCount);
    }

    /// <summary><paramref name="value"/> × <see cref="Factor"/>(<paramref name="count"/>).</summary>
    public static double Apply(double value, double count) => value * Factor(count);
}
