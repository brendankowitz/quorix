// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeEdgeStore : IEdgeStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(EdgeType, NodeRef, NodeRef), Edge> _edges = [];

    public IReadOnlyCollection<Edge> All { get { lock (_gate) { return [.. _edges.Values]; } } }

    public Task AddAsync(Edge edge, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _edges.TryAdd((edge.Type, edge.From, edge.To), edge);
            return Task.CompletedTask;
        }
    }

    public Task<Page<Edge>> ListOutgoingAsync(NodeRef from, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Edge>([.. All.Where(e => e.From == from && (type is null || e.Type == type))], null));

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Edge>([.. All.Where(e => e.To == target && (type is null || e.Type == type))], null));
}
