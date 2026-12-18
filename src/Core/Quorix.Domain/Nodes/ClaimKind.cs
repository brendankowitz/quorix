// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>The role of a claim within its thesis. Persisted as small integers; never renumber.</summary>
public enum ClaimKind
{
    /// <summary>A claim proper: the thesis's testable prediction.</summary>
    Claim = 1,

    /// <summary>An intermediate milestone the thesis expects on the way.</summary>
    Signpost = 2,

    /// <summary>A kill criterion; scored like any other claim.</summary>
    Kill = 3,
}
