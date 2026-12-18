// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Comparison between an observed metric value and a claim's target. Persisted as small integers; never renumber.</summary>
public enum ComparisonOp
{
    /// <summary>Greater than.</summary>
    Gt = 1,

    /// <summary>Greater than or equal.</summary>
    Ge = 2,

    /// <summary>Less than.</summary>
    Lt = 3,

    /// <summary>Less than or equal.</summary>
    Le = 4,

    /// <summary>Exactly equal, in micro-units.</summary>
    Eq = 5,
}
