// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// Critiques of a node, top-level ones split by stance, with replies nested to the depth asked. A reply
/// under a critique that is not shown is not shown either. At most <see cref="PublicTheses.MaxCritiques"/>
/// critiques are read; <c>truncated</c> says when there may be more.
/// </summary>
public sealed class GetDebateHandler(AgentNodes nodes, PublicTheses theses) : IRequestHandler<GetDebate, QxResult<DebateResult>>
{
    public async Task<QxResult<DebateResult>> HandleAsync(GetDebate request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Depth is < 0 or > GetDebate.MaxDepth)
        {
            return QxResult.Failure<DebateResult>(QxError.Invalid("depth", $"Use a depth of 0 to {GetDebate.MaxDepth}; 0 lists critiques without replies."));
        }

        if (!NodeRef.TryParse(request.TargetId, out NodeRef target) || await nodes.GetAsync(target, cancellationToken) is not { } shown)
        {
            return QxResult.Failure<DebateResult>(QxError.NotFound("No visible node has that ID; check it with qx_get."));
        }

        var critiques = await theses.CritiquesAsync(target, cancellationToken);
        Dictionary<QxId, List<AgentNode>> children = [];
        List<(Stance Stance, AgentNode Node)> top = [];
        Dictionary<string, QxId> idOf = new(StringComparer.Ordinal);
        foreach ((Critique critique, _, _) in critiques)
        {
            if (await nodes.GetAsync(new NodeRef(NodeType.Critique, critique.Id), cancellationToken) is not { } node)
            {
                continue;
            }

            idOf[node.Id] = critique.Id;
            if (critique.InReplyTo is { } parent)
            {
                (children.TryGetValue(parent, out List<AgentNode>? list) ? list : children[parent] = []).Add(node);
            }
            else
            {
                top.Add((critique.Stance, node));
            }
        }

        DebateEntry Entry(AgentNode node, int depth) => new(
            node,
            depth >= request.Depth || !children.TryGetValue(idOf[node.Id], out List<AgentNode>? replies) ? [] : [.. replies.Select(r => Entry(r, depth + 1))]);

        return QxResult.Success(new DebateResult(
            shown,
            [.. top.Where(t => t.Stance == Stance.Challenges).Select(t => Entry(t.Node, 0))],
            [.. top.Where(t => t.Stance == Stance.Supports).Select(t => Entry(t.Node, 0))],
            critiques.Count >= PublicTheses.MaxCritiques));
    }
}
