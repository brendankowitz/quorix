// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>Hidden and absent nodes are reported alike, in <c>not_found</c>, by their canonical reference.</summary>
public sealed class GetNodesHandler(AgentNodes nodes) : IRequestHandler<GetNodes, QxResult<GetNodesResult>>
{
    public async Task<QxResult<GetNodesResult>> HandleAsync(GetNodes request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate(default) is { } invalid)
        {
            return QxResult.Failure<GetNodesResult>(invalid);
        }

        List<NodeRef> refs = [.. request.Ids.Select(NodeRef.Parse)];

        List<AgentNode> found = [];
        List<string> missing = [];
        foreach (NodeRef node in refs.Distinct())
        {
            AgentNode? shown = node.Type == NodeType.Claim
                ? await nodes.GetClaimAsync(node.Id, request.AgentId, cancellationToken)
                : await nodes.GetAsync(node, cancellationToken);
            if (shown is not null)
            {
                found.Add(shown);
            }
            else
            {
                missing.Add(node.ToString());
            }
        }

        return QxResult.Success(new GetNodesResult(found, missing));
    }
}
