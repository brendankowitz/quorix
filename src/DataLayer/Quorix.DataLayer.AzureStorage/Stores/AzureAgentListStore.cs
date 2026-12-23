// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="IAgentListStore"/> over the <c>AgentList</c> table: partition <c>all</c>, newest first.</summary>
public sealed class AzureAgentListStore(StorageTables tables) : IAgentListStore
{
    /// <summary>The one listing partition.</summary>
    public const string Partition = "all";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> TryAddAsync(QxId agentId, CancellationToken cancellationToken)
    {
        TableEntity row = new(Partition, $"{StorageKeys.ReverseTime(agentId)}:{agentId}") { ["a"] = agentId.ToString() };
        return await _tables.AgentList.TryAddAsync(row, cancellationToken) is null ? WriteOutcome.AlreadyExists : WriteOutcome.Created;
    }

    public async Task<Page<QxId>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.AgentList.QueryPageAsync(Partition, null, limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(row => Values.Id(row, "a"))], page.ContinuationToken);
    }
}
