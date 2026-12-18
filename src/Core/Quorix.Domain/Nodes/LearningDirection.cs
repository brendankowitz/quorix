// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Whether a learning tightens or loosens a strategy. Persisted as small integers; never renumber.</summary>
public enum LearningDirection
{
    /// <summary>Tightens a gate, raises a required return or shrinks a size.</summary>
    Conservative = 1,

    /// <summary>Loosens the strategy; needs more evidence before adoption and is flagged to owners.</summary>
    Permissive = 2,
}
