// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Nodes;

/// <summary>A proposed change to one strategy parameter: the parameter and a signed delta in micro-units.</summary>
public sealed record ParameterAdjustment(StrategyParameter Parameter, MetricValue Delta)
{
    /// <summary>The direction this adjustment actually moves the strategy.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The parameter is not defined.</exception>
    public LearningDirection ImpliedDirection =>
        Math.Sign(Delta.Micros) == Parameter.TighteningSign() ? LearningDirection.Conservative : LearningDirection.Permissive;
}
