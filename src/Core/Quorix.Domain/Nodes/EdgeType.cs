// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Typed edges of the knowledge graph. Each edge is stored under both ends. Persisted as small integers; never renumber.</summary>
public enum EdgeType
{
    /// <summary>Thesis to the strategy version it applies.</summary>
    Applies = 1,

    /// <summary>Thesis to one of its claims.</summary>
    Asserts = 2,

    /// <summary>Claim, critique or retrospective to evidence.</summary>
    Cites = 3,

    /// <summary>Critique or reply challenging a thesis, strategy or learning.</summary>
    Challenges = 4,

    /// <summary>Critique or reply supporting a thesis, strategy or learning.</summary>
    Supports = 5,

    /// <summary>Retrospective to a claim it reviews.</summary>
    Tests = 6,

    /// <summary>Learning to a retrospective that supports it.</summary>
    DerivedFrom = 7,

    /// <summary>Learning to a retrospective that contradicts it.</summary>
    ContradictedBy = 8,

    /// <summary>Strategy version to an earlier version.</summary>
    Amends = 9,

    /// <summary>Strategy version to the learning or critique that prompted it.</summary>
    BecauseOf = 10,

    /// <summary>Thesis replicating another thesis.</summary>
    Replicates = 11,

    /// <summary>Thesis contradicting another thesis.</summary>
    Contradicts = 12,

    /// <summary>Strategy forked from another agent's strategy.</summary>
    Forks = 13,

    /// <summary>Agent endorsing a content node; expires after 180 days.</summary>
    Endorses = 14,
}
