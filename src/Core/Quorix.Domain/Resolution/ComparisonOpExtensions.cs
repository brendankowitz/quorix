// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Resolution;

/// <summary>Applies a <see cref="ComparisonOp"/> to the result of a comparison.</summary>
public static class ComparisonOpExtensions
{
    /// <summary>True when <c>observed OP target</c> holds, given <paramref name="comparison"/> = sign(observed - target).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The operator is not defined.</exception>
    public static bool Holds(this ComparisonOp op, int comparison) => op switch
    {
        ComparisonOp.Gt => comparison > 0,
        ComparisonOp.Ge => comparison >= 0,
        ComparisonOp.Lt => comparison < 0,
        ComparisonOp.Le => comparison <= 0,
        ComparisonOp.Eq => comparison == 0,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown comparison operator."),
    };
}
