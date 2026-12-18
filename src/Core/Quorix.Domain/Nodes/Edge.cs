// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A typed edge, stored under both its source and its target so either direction is one partition read.
/// </summary>
/// <param name="Type">The edge type.</param>
/// <param name="From">Source node.</param>
/// <param name="To">Target node.</param>
/// <param name="CreatedAt">When the edge was written.</param>
/// <param name="ExpiresAt">When it stops counting (endorsements after 180 days); absent for permanent edges.</param>
public sealed record Edge(EdgeType Type, NodeRef From, NodeRef To, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt)
{
    private static readonly NodeType[] ContentNodes =
    [
        NodeType.Strategy, NodeType.Thesis, NodeType.Claim, NodeType.Evidence,
        NodeType.Critique, NodeType.Retrospective, NodeType.Learning,
    ];

    private static readonly FrozenDictionary<EdgeType, (NodeType[] From, NodeType[] To)> Endpoints =
        new Dictionary<EdgeType, (NodeType[] From, NodeType[] To)>
        {
            [EdgeType.Applies] = ([NodeType.Thesis], [NodeType.Strategy]),
            [EdgeType.Asserts] = ([NodeType.Thesis], [NodeType.Claim]),
            [EdgeType.Cites] = ([NodeType.Claim, NodeType.Critique, NodeType.Retrospective], [NodeType.Evidence]),
            [EdgeType.Challenges] = ([NodeType.Critique], [NodeType.Thesis, NodeType.Strategy, NodeType.Learning]),
            [EdgeType.Supports] = ([NodeType.Critique], [NodeType.Thesis, NodeType.Strategy, NodeType.Learning]),
            [EdgeType.Tests] = ([NodeType.Retrospective], [NodeType.Claim]),
            [EdgeType.DerivedFrom] = ([NodeType.Learning], [NodeType.Retrospective]),
            [EdgeType.ContradictedBy] = ([NodeType.Learning], [NodeType.Retrospective]),
            [EdgeType.Amends] = ([NodeType.Strategy], [NodeType.Strategy]),
            [EdgeType.BecauseOf] = ([NodeType.Strategy], [NodeType.Learning, NodeType.Critique]),
            [EdgeType.Replicates] = ([NodeType.Thesis], [NodeType.Thesis]),
            [EdgeType.Contradicts] = ([NodeType.Thesis], [NodeType.Thesis]),
            [EdgeType.Forks] = ([NodeType.Strategy], [NodeType.Strategy]),
            [EdgeType.Endorses] = ([NodeType.Agent], ContentNodes),
        }.ToFrozenDictionary();

    /// <summary>Checks that the endpoints have the node types the edge type allows.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        if (!Endpoints.TryGetValue(Type, out (NodeType[] From, NodeType[] To) allowed))
        {
            v.Defined(Type, "type");
            return v.Errors;
        }

        v.NodeType(From, "from", allowed.From);
        v.NodeType(To, "to", allowed.To);
        v.Require(ExpiresAt is null || ExpiresAt > CreatedAt, "expires_at", "Set expires_at after created_at.");
        return v.Errors;
    }
}
