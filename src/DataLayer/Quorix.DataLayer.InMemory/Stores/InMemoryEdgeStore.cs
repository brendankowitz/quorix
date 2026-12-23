// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IEdgeStore"/>. Adding an existing edge keeps the first copy.</summary>
public sealed class InMemoryEdgeStore(InMemoryDatabase database) : IEdgeStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task AddAsync(Edge edge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edge);
        lock (_db.Gate)
        {
            _db.Edges.TryAdd((edge.Type, edge.From, edge.To), edge);
        }

        return Task.CompletedTask;
    }

    public Task<Edge?> GetAsync(EdgeType type, NodeRef from, NodeRef target, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Edges.GetValueOrDefault((type, from, target)));
        }
    }

    public Task<Page<Edge>> ListOutgoingAsync(NodeRef from, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"edges-out:{from}:{type}",
                _db.Edges.Values.Where(e => e.From == from && (type is null || e.Type == type)).Select(e => ($"{OrderKeys.Edge(e.Type)}:{e.To}", e)),
                limit,
                continuationToken));
        }
    }

    public async Task<Page<Edge?>> ListOutgoingRowsAsync(NodeRef from, EdgeType type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<Edge> page = await ListOutgoingAsync(from, type, limit, continuationToken, cancellationToken);
        return new Page<Edge?>([.. page.Items.Select(e => e.Validate().Count == 0 ? e : null)], page.ContinuationToken);
    }

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"edges-in:{target}:{type}",
                _db.Edges.Values.Where(e => e.To == target && (type is null || e.Type == type)).Select(e => ($"{OrderKeys.Edge(e.Type)}:{e.From}", e)),
                limit,
                continuationToken));
        }
    }

    public async Task<Page<Edge?>> ListIncomingRowsAsync(NodeRef target, EdgeType type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<Edge> page = await ListIncomingAsync(target, type, limit, continuationToken, cancellationToken);
        return new Page<Edge?>([.. page.Items.Select(e => e.Validate().Count == 0 ? e : null)], page.ContinuationToken);
    }
}
