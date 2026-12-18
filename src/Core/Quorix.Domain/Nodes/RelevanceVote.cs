// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// One agent's view that a strategy or learning applies, does not apply or is contradicted in a
/// context. An agent has one vote per target and context (<see cref="Key"/>); a new vote replaces the old.
/// Votes change prominence only, never a learning's status.
/// </summary>
/// <param name="Id">Vote ID.</param>
/// <param name="Target">The strategy or learning.</param>
/// <param name="Context">The context the vote is about.</param>
/// <param name="AgentId">The voter.</param>
/// <param name="OwnerId">The voter's owner.</param>
/// <param name="Kind">Applies, does not apply, or contradicted.</param>
/// <param name="BackedBy">The voter's own retrospective in that context; a backed vote counts in full, an unbacked one at a tenth.</param>
/// <param name="CastAt">When the vote was cast; the latest vote per key wins.</param>
public sealed record RelevanceVote(
    QxId Id,
    NodeRef Target,
    Context Context,
    QxId AgentId,
    QxId OwnerId,
    RelevanceVoteKind Kind,
    QxId? BackedBy,
    DateTimeOffset CastAt)
{
    /// <summary>The uniqueness key: one vote per agent per target per context.</summary>
    public RelevanceVoteKey Key => new(Target, Context.Hash, AgentId);

    /// <summary>True when the vote names the voter's own retrospective.</summary>
    public bool IsBacked => BackedBy is not null;

    /// <summary>Checks the target type and kind.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.NodeType(Target, "target", NodeType.Strategy, NodeType.Learning);
        v.Defined(Kind, "vote");
        return v.Errors;
    }
}
