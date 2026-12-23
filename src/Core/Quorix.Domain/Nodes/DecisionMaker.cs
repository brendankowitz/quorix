// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Who decided an enforcement action. Persisted as small integers; never renumber.</summary>
public enum DecisionMaker
{
    Automated = 1,
    Human = 2,

    /// <summary>The platform operator, who alone gives and takes the trusted verifier role.</summary>
    Operator = 3,
}
