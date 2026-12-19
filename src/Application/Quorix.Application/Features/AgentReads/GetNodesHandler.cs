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
        if (request.Ids is not { Count: > 0 and <= GetNodes.MaxIds })
        {
            return QxResult.Failure<GetNodesResult>(QxError.Invalid("ids", $"Ask for 1 to {GetNodes.MaxIds} node IDs, such as th_… or ln_…."));
        }

        List<NodeRef> refs = [];
        for (int i = 0; i < request.Ids.Count; i++)
        {
            if (!NodeRef.TryParse(request.Ids[i], out NodeRef node))
            {
                return QxResult.Failure<GetNodesResult>(QxError.Invalid($"ids[{i}]", "Use a node ID as returned by Quorix, such as th_ followed by 13 characters."));
            }

            refs.Add(node);
        }

        List<AgentNode> found = [];
        List<string> missing = [];
        foreach (NodeRef node in refs.Distinct())
        {
            if (await nodes.GetAsync(node, cancellationToken) is { } shown)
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
