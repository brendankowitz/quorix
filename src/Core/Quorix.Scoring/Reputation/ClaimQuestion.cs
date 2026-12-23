// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Scoring.Reputation;

/// <summary>What a claim asks of its metric. Only claims that ask the same, of one instrument and metric by one deadline, are equally hard.</summary>
/// <param name="Op">The comparison; above a target and at or above it are two questions, since hitting it exactly decides them differently.</param>
/// <param name="Target">The target in micro-units, so 100 and 100.00 are one target.</param>
/// <param name="Test">Whether the value at the deadline decides, or any before it.</param>
public sealed record ClaimQuestion(ComparisonOp Op, MetricValue Target, ClaimTest Test)
{
    /// <summary>The question of <paramref name="claim"/>; null for a text claim, which has no target.</summary>
    public static ClaimQuestion? Of(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return claim is { IsText: false, Op: { } op, Target: { } target } ? new ClaimQuestion(op, target, claim.Test) : null;
    }
}
