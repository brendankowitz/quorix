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
/// partition range.
/// </summary>
/// <remarks>
/// The <c>EdgesOut</c> row is the record: it is inserted if absent, so re-adding an edge keeps the first
/// copy. The <c>EdgesIn</c> row is a projection of it, written only after it and always from the stored
/// winner, so both ends carry the same data after a retry with a different time, a partial failure or
/// concurrent adds. Replacing the projection also repairs one written by an earlier, divergent attempt.
/// </remarks>
public sealed class AzureEdgeStore(StorageTables tables) : IEdgeStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task AddAsync(Edge edge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edge);
        TableEntity outgoing = GraphEntities.EdgeOut(edge);
        Edge stored = edge;
        if (await _tables.EdgesOut.TryAddAsync(outgoing, cancellationToken) is null)
        {
            stored = GraphEntities.ToEdge(
                await _tables.EdgesOut.GetAsync(outgoing.PartitionKey, outgoing.RowKey, cancellationToken)
                ?? throw new InvalidOperationException($"The {edge.Type} edge from {edge.From} to {edge.To} was reported present but cannot be read."));
        }

        await _tables.EdgesIn.UpsertEntityAsync(GraphEntities.EdgeIn(stored), TableUpdateMode.Replace, cancellationToken);
    }

    public async Task<Edge?> GetAsync(EdgeType type, NodeRef from, NodeRef target, CancellationToken cancellationToken) =>
        await _tables.EdgesOut.GetAsync(StorageKeys.NodePartition(from), StorageKeys.EdgeOutRow(type, target), cancellationToken) is { } row
            ? GraphEntities.ToEdge(row)
            : null;

    public Task<Page<Edge>> ListOutgoingAsync(NodeRef from, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(_tables.EdgesOut, from, type, limit, continuationToken, GraphEntities.ToEdge, cancellationToken);

    public Task<Page<Edge?>> ListOutgoingRowsAsync(NodeRef from, EdgeType type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(_tables.EdgesOut, from, type, limit, continuationToken, row => ReadOrNull(row, GraphEntities.EdgeOut), cancellationToken);

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(_tables.EdgesIn, target, type, limit, continuationToken, GraphEntities.ToEdge, cancellationToken);

    public Task<Page<Edge?>> ListIncomingRowsAsync(NodeRef target, EdgeType type, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListAsync(_tables.EdgesIn, target, type, limit, continuationToken, row => ReadOrNull(row, GraphEntities.EdgeIn), cancellationToken);

    // Null when a property is missing, malformed or out of range, the edge is one no write allows (such as a source of the
    // wrong type), or it is another edge than the row's key names.
    private static Edge? ReadOrNull(TableEntity row, Func<Edge, TableEntity> write)
    {
        try
        {
            Edge edge = GraphEntities.ToEdge(row);
            if (edge.Validate().Count > 0)
            {
                return null;
            }

            TableEntity expected = write(edge);
            return row.PartitionKey == expected.PartitionKey && row.RowKey == expected.RowKey ? edge : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<Page<T>> ListAsync<T>(
        TableClient table, NodeRef node, EdgeType? type, int limit, string? continuationToken, Func<TableEntity, T> read, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await table.QueryPageAsync(
            StorageKeys.NodePartition(node),
            type is { } t ? StorageKeys.EdgeTypePrefix(t) : null,
            limit,
            continuationToken,
            cancellationToken);
        return new Page<T>([.. page.Items.Select(read)], page.ContinuationToken);
    }
}
