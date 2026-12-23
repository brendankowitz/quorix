// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IStrategyListStore"/> over the <c>StrategyList</c> table: partitions <c>all</c> and
/// <c>agent:{agentId}</c>, both newest first.
/// </summary>
public sealed class AzureStrategyListStore(StorageTables tables) : IStrategyListStore
{
    /// <summary>The partition that lists every strategy.</summary>
    public const string Partition = "all";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> TryAddAsync(QxId strategyId, QxId agentId, CancellationToken cancellationToken)
    {
        // Both are always tried: either row can be the one an earlier stop left out.
        bool all = await InsertAsync(Partition, strategyId, agentId, cancellationToken);
        bool byAgent = await InsertAsync(AgentPartition(agentId), strategyId, agentId, cancellationToken);
        return all || byAgent ? WriteOutcome.Created : WriteOutcome.AlreadyExists;
    }

    public Task<Page<StrategyListRow>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ReadAsync(Partition, limit, continuationToken, cancellationToken);

    public Task<Page<StrategyListRow>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ReadAsync(AgentPartition(agentId), limit, continuationToken, cancellationToken);

    /// <summary>The partition that lists one agent's strategies.</summary>
    public static string AgentPartition(QxId agentId) => $"agent:{agentId}";

    /// <summary>Row key: reverse ID, then the ID, so newer strategies sort first.</summary>
    public static string RowKey(QxId strategyId) => $"{StorageKeys.ReverseTime(strategyId)}:{strategyId}";

    private async Task<bool> InsertAsync(string partition, QxId strategyId, QxId agentId, CancellationToken cancellationToken) =>
        await _tables.StrategyList.TryAddAsync(new TableEntity(partition, RowKey(strategyId)) { ["a"] = agentId.ToString() }, cancellationToken) is not null;

    private async Task<Page<StrategyListRow>> ReadAsync(string partition, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.StrategyList.QueryPageAsync(partition, null, limit, continuationToken, cancellationToken);
        return new Page<StrategyListRow>([.. page.Items.Select(row => new StrategyListRow(StrategyOf(row), AgentOf(row)))], page.ContinuationToken);
    }

    // The whole key must be the one written for the ID: a row sorted under another prefix would break the order a cursor resumes by.
    private static QxId? StrategyOf(TableEntity row) =>
        QxId.TryParse(row.RowKey[(row.RowKey.IndexOf(':', StringComparison.Ordinal) + 1)..], out QxId id) && row.RowKey == RowKey(id) ? id : null;

    private static QxId? AgentOf(TableEntity row) =>
        row.TryGetValue("a", out object? value) && value is string text && QxId.TryParse(text, out QxId id) ? id : null;
}
