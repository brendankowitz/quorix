// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>One reputation component for one agent: its z-normalised, decayed value and the count of resolved items behind it.</summary>
public readonly record struct ComponentScore(double Value, int Count)
{
    /// <summary>The value shrunk toward zero by n / (n + 30).</summary>
    public double Shrunk => Shrinkage.Apply(Value, Count);
}
