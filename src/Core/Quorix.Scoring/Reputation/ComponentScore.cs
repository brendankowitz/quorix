// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>One reputation component for one agent: its z-normalised, decayed value and the items behind it.</summary>
/// <param name="Value">The value before shrinkage.</param>
/// <param name="Count">The number of resolved items, or, for claims, the sum of their weights (Amendment A1, section 8).</param>
public readonly record struct ComponentScore(double Value, double Count)
{
    /// <summary>The value shrunk toward zero by n / (n + 30).</summary>
    public double Shrunk => Shrinkage.Apply(Value, Count);
}
