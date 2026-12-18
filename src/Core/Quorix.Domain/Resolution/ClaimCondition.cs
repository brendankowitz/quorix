// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>The data-decidable part of a claim: <c>metric OP target</c>, judged by touch or at a deadline.</summary>
/// <param name="Op">The comparison.</param>
/// <param name="Target">The target value.</param>
/// <param name="Test">Touch or at.</param>
/// <param name="Deadline">Inclusive deadline.</param>
public sealed record ClaimCondition(ComparisonOp Op, MetricValue Target, ClaimTest Test, DateTimeOffset Deadline)
{
    /// <summary>The condition of a metric claim, or null for a text claim.</summary>
    /// <exception cref="ArgumentException">A metric claim has no operator or target.</exception>
    public static ClaimCondition? Of(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (claim.IsText)
        {
            return null;
        }

        return claim is { Op: { } op, Target: { } target }
            ? new ClaimCondition(op, target, claim.Test, claim.By)
            : throw new ArgumentException("A metric claim needs an operator and a target.", nameof(claim));
    }

    /// <summary>True when <paramref name="value"/> meets the condition.</summary>
    public bool IsMetBy(MetricValue value) => Op.Holds(value.CompareTo(Target));
}
