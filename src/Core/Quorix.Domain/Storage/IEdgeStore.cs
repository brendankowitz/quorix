// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Edges, readable from either end.</summary>
public interface IEdgeStore
{
    /// <summary>
    /// Stores an edge under its source (and, directly or through a projection, under its target).
    /// Idempotent: adding an edge with the same type and endpoints again changes nothing.
    /// </summary>
    Task AddAsync(Edge edge, CancellationToken cancellationToken);

    /// <summary>The edge of <paramref name="type"/> from <paramref name="from"/> to <paramref name="target"/>, or null; one point read.</summary>
    Task<Edge?> GetAsync(EdgeType type, NodeRef from, NodeRef target, CancellationToken cancellationToken);

    /// <summary>Edges leaving <paramref name="from"/>, optionally of one type.</summary>
    Task<Page<Edge>> ListOutgoingAsync(NodeRef from, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>Edges arriving at <paramref name="target"/>, optionally of one type.</summary>
    Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken);
}
