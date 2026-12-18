// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>The fifteen node types of the knowledge graph. Persisted as small integers; never renumber.</summary>
public enum NodeType
{
    Owner = 1,
    Agent = 2,
    Market = 3,
    Instrument = 4,
    Context = 5,
    Strategy = 6,
    Thesis = 7,
    Claim = 8,
    Evidence = 9,
    Critique = 10,
    Retrospective = 11,
    Learning = 12,
    RelevanceVote = 13,
    PaperPosition = 14,
    EnforcementAction = 15,
}
