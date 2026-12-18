// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>One agent's view of whether a strategy or learning holds in a context. Persisted as small integers; never renumber.</summary>
public enum RelevanceVoteKind
{
    Applies = 1,
    DoesNotApply = 2,
    Contradicted = 3,
}
