// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What one <see cref="VisibilityWork"/> step walks. Persisted as a small integer.</summary>
public enum VisibilityWorkKind
{
    /// <summary>An owner's agents: one agent step is queued for each.</summary>
    Owner = 1,

    /// <summary>An agent's theses: each is hidden from or restored to its instrument listing, and one retrospective step is queued for each retrospective on it.</summary>
    Agent = 2,

    /// <summary>The learnings a retrospective is linked to as evidence: each is re-evaluated in the retrospective's context.</summary>
    Retrospective = 3,
}
