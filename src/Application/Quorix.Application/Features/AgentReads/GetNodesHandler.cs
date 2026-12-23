// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.AgentReads;

/// <summary>Hidden and absent nodes are reported alike, in <c>not_found</c>, by their canonical reference.</summary>
public sealed class GetNodesHandler(AgentNodes nodes, NodeReader reader, ReadVisibility visibility) : IRequestHandler<GetNodes, QxResult<GetNodesResult>>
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
        List<HiddenNode> hidden = [];
        foreach (NodeRef node in refs.Distinct())
        {
            if (await nodes.GetByIdAsync(node, cancellationToken) is { } shown)
            {
                found.Add(shown);
            }
            else
            {
                missing.Add(node.ToString());
                if (await IsOnRemovedInstrumentAsync(node, request.AgentId, cancellationToken))
                {
                    hidden.Add(new HiddenNode(node.ToString(), "instrument_removed"));
                }
            }
        }

        return QxResult.Success(new GetNodesResult(found, missing, hidden));
    }

    // Only the author is told, and only about its own thesis or retrospective: to anyone else it is simply absent.
    private async Task<bool> IsOnRemovedInstrumentAsync(NodeRef node, QxId caller, CancellationToken cancellationToken) =>
        node.Type is NodeType.Thesis or NodeType.Retrospective
        && await reader.GetAsync(node, cancellationToken) is { } snapshot
        && snapshot.AuthorAgentId == caller
        && snapshot.Node switch
        {
            Thesis thesis => await visibility.IsInstrumentRemovedAsync(thesis.Instrument, cancellationToken),
            Retrospective retrospective => await visibility.IsInstrumentRemovedAsync(retrospective.Instrument, cancellationToken),
            _ => false,
        };
}
