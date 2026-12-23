// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// Breadth-first from the node, following the edge types asked for (all when none), to at most
/// <see cref="GetLineage.MaxDepth"/> hops and <see cref="GetLineage.MaxNodes"/> nodes. Nodes that are not
/// shown are not entered, so the walk never passes through hidden content; claims and evidence are
/// parts of their thesis and are not returned as nodes. Each node's edges of a type and direction are read
/// for at most <see cref="PagesPerNode"/> pages, so edges to hidden nodes cannot hide later visible ones;
/// when edges remain unread past that, or the node budget is spent, the result is marked truncated.
/// </summary>
public sealed class GetLineageHandler(AgentNodes nodes, IEdgeStore edges) : IRequestHandler<GetLineage, QxResult<LineageResult>>
{
    private const int EdgesPerPage = 50;

    /// <summary>The most pages of one node's edges of one type and direction a walk reads.</summary>
    public const int PagesPerNode = 4;

    public async Task<QxResult<LineageResult>> HandleAsync(GetLineage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate(default) is { } invalid)
        {
            return QxResult.Failure<LineageResult>(invalid);
        }

        if (!NodeRef.TryParse(request.Id, out NodeRef root) || await nodes.GetByIdAsync(root, cancellationToken) is not { } rootNode)
        {
            return QxResult.Failure<LineageResult>(QxError.NotFound("No visible node has that ID; check it with qx_get."));
        }

        if (await nodes.GetAsync(root, cancellationToken) is null)
        {
            // Served only because it was asked for by its own ID. Nothing names such a node, so its edges are not shown.
            return QxResult.Success(new LineageResult(root.ToString(), [rootNode], [], Truncated: false));
        }

        Dictionary<NodeRef, AgentNode> reached = new() { [root] = rootNode };
        HashSet<(EdgeType, NodeRef, NodeRef)> seen = [];
        List<LineageEdge> found = [];
        List<NodeRef> frontier = [root];
        bool truncated = false, full = false;
        EdgeType?[] types = request.EdgeTypes.Count == 0 ? [null] : [.. request.EdgeTypes.Distinct().Select(t => (EdgeType?)t)];

        // Reads up to PagesPerNode pages into around; false when a continuation is left unread.
        async Task<bool> ReadAsync(Func<string?, Task<Page<Edge>>> read, List<Edge> around)
        {
            string? token = null;
            for (int page = 0; page < PagesPerNode; page++)
            {
                Page<Edge> edgesPage = await read(token);
                around.AddRange(edgesPage.Items);
                if ((token = edgesPage.ContinuationToken) is null)
                {
                    return true;
                }
            }

            return false;
        }

        for (int hop = 0; hop < request.Depth && frontier.Count > 0 && !full; hop++)
        {
            List<NodeRef> next = [];
            foreach (NodeRef node in frontier)
            {
                foreach (EdgeType? type in types)
                {
                    List<Edge> around = [];
                    if (request.Direction is LineageDirection.Out or LineageDirection.Both
                        && !await ReadAsync(token => edges.ListOutgoingAsync(node, type, EdgesPerPage, token, cancellationToken), around))
                    {
                        truncated = true;
                    }

                    if (request.Direction is LineageDirection.In or LineageDirection.Both
                        && !await ReadAsync(token => edges.ListIncomingAsync(node, type, EdgesPerPage, token, cancellationToken), around))
                    {
                        truncated = true;
                    }

                    foreach (Edge edge in around)
                    {
                        NodeRef other = edge.From == node ? edge.To : edge.From;
                        if (!reached.ContainsKey(other))
                        {
                            if (reached.Count >= GetLineage.MaxNodes)
                            {
                                truncated = full = true;
                                continue;
                            }

                            if (await nodes.GetNeighborAsync(other, cancellationToken) is not { } shown)
                            {
                                continue;
                            }

                            reached[other] = shown;
                            next.Add(other);
                        }

                        if (seen.Add((edge.Type, edge.From, edge.To)))
                        {
                            found.Add(new LineageEdge(ViewNames.Snake(edge.Type), edge.From.ToString(), edge.To.ToString(), edge.CreatedAt));
                        }
                    }
                }
            }

            frontier = next;
        }

        return QxResult.Success(new LineageResult(root.ToString(), [.. reached.Values], found, truncated));
    }
}
