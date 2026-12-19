// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IEdgeStore"/>: each edge is written under its source in <c>EdgesOut</c> and under its target
/// in <c>EdgesIn</c>, keyed by type then the other end, so either direction (optionally one type) is one
/// partition range. Both writes are insert-if-absent, so re-adding an edge keeps the first copy.
/// </summary>
public sealed class AzureEdgeStore(StorageTables tables) : IEdgeStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task AddAsync(Edge edge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edge);
        await Task.WhenAll(
            _tables.EdgesOut.TryAddAsync(GraphEntities.EdgeOut(edge), cancellationToken),
            _tables.EdgesIn.TryAddAsync(GraphEntities.EdgeIn(edge), cancellationToken));
    }

    public Task<Page<Edge>> ListOutgoingAsync(NodeRef from, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(_tables.EdgesOut, from, type, limit, continuationToken, cancellationToken);

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(_tables.EdgesIn, target, type, limit, continuationToken, cancellationToken);

    private static async Task<Page<Edge>> ListAsync(TableClient table, NodeRef node, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await table.QueryPageAsync(
            StorageKeys.NodePartition(node),
            type is { } t ? StorageKeys.EdgeTypePrefix(t) : null,
            limit,
            continuationToken,
            cancellationToken);
        return new Page<Edge>([.. page.Items.Select(GraphEntities.ToEdge)], page.ContinuationToken);
    }
}
