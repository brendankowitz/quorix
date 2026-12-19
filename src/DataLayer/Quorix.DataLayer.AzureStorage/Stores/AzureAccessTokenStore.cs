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
/// <see cref="IAccessTokenStore"/> in <c>AccessTokens</c>: partition the agent ID, row the SHA-256 of the
/// token (64 hex). Properties: <c>k</c> key thumbprint, <c>n</c> key incarnation (absent on rows from before incarnations, read as empty), <c>s</c> scope flags, <c>i</c> issued and <c>x</c>
/// expiry ticks. The token itself is never stored.
/// </summary>
public sealed class AzureAccessTokenStore(StorageTables tables) : IAccessTokenStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> AddAsync(AccessTokenRecord token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        TableEntity entity = new(StorageKeys.ObjectPartition(token.AgentId), token.TokenHash.Value)
        {
            ["k"] = token.KeyThumbprint,
            ["n"] = token.KeyIncarnation,
            ["s"] = (int)token.Scopes,
            ["i"] = Values.Ticks(token.IssuedAt),
            ["x"] = Values.Ticks(token.ExpiresAt),
        };
        return Writes.InsertComparingAsync(_tables.AccessTokens, entity, cancellationToken);
    }

    public async Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken) =>
        await _tables.AccessTokens.GetAsync(StorageKeys.ObjectPartition(agentId), tokenHash.Value, cancellationToken) is { } row
            ? Read(agentId, row)
            : null;

    public async Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int live = 0;
        string partition = StorageKeys.ObjectPartition(agentId);
        await foreach (TableEntity row in _tables.AccessTokens.QueryAsync<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {partition}"), select: ["PartitionKey", "RowKey", "x"], cancellationToken: cancellationToken))
        {
            if (Values.Time(row, "x") <= now)
            {
                await _tables.AccessTokens.DeleteIfUnchangedAsync(row, cancellationToken);
            }
            else
            {
                live++;
            }
        }

        return live;
    }

    private static AccessTokenRecord Read(QxId agentId, TableEntity row) => new(
        agentId,
        ContentHash.TryParse(row.RowKey, out ContentHash hash) ? hash : throw new InvalidDataException($"Row key {row.RowKey} is not a token hash."),
        Values.String(row, "k"),
        row.GetGuid("n") ?? Guid.Empty,
        (AccessScopes)Values.Int(row, "s"),
        Values.Time(row, "i"),
        Values.Time(row, "x"));
}
