// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IStrategyStore"/> over the <c>Strategies</c> table (<c>head</c>, <c>v:{n}</c>,
/// <c>ctx:{hash}</c> per strategy) with scorecards projected into <c>ByContext</c>, best first.
/// </summary>
public sealed class AzureStrategyStore(StorageTables tables) : IStrategyStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> PublishAsync(Strategy strategy, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        return Writes.PublishVersionAsync(_tables.Strategies, StrategyEntities.Version(strategy, hash), [], strategy.Version, hash, cancellationToken);
    }

    public async Task<Strategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        string partitionKey = StorageKeys.ObjectPartition(strategyId);
        if (version is null)
        {
            TableEntity? head = await _tables.Strategies.GetAsync(partitionKey, StorageKeys.Head, cancellationToken);
            if (head is null)
            {
                return null;
            }

            version = Values.Int(head, "v");
        }

        return await _tables.Strategies.GetAsync(partitionKey, StorageKeys.VersionRow(version.Value), cancellationToken) is { } row
            ? StrategyEntities.ToStrategy(row)
            : null;
    }

    public async Task<ContentHash?> GetHashAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        string partitionKey = StorageKeys.ObjectPartition(strategyId);
        if (version is null)
        {
            TableEntity? head = await _tables.Strategies.GetAsync(partitionKey, StorageKeys.Head, ["v"], cancellationToken);
            if (head is null)
            {
                return null;
            }

            version = Values.Int(head, "v");
        }

        return await _tables.Strategies.GetAsync(partitionKey, StorageKeys.VersionRow(version.Value), ["h"], cancellationToken) is { } row
            ? Values.OptionalHash(row, "h")
            : null;
    }

    public async Task<Page<QxId>> ListStrategyIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        string filter = TableClient.CreateQueryFilter($"RowKey eq {StorageKeys.Head}");
        Page<TableEntity> page = await _tables.Strategies.QueryFilteredPageAsync(filter, "strategies\nhead", limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(row => QxId.Parse(row.PartitionKey))], page.ContinuationToken);
    }

    public async Task<Versioned<StrategyScorecard>?> GetScorecardAsync(QxId strategyId, string contextHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contextHash);
        return await _tables.Strategies.GetAsync(StorageKeys.ObjectPartition(strategyId), StorageKeys.ContextRow(contextHash), cancellationToken) is { } row
            ? new Versioned<StrategyScorecard>(StrategyEntities.ToScorecard(row), row.Token())
            : null;
    }

    public Task<ConditionalWriteResult> SaveScorecardAsync(StrategyScorecard scorecard, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        string rowKey = StorageKeys.StrategyByContextRow(scorecard);
        return ContextProjection.SaveAsync(
            _tables.Strategies,
            _tables.ByContext,
            StrategyEntities.Scorecard(scorecard),
            expected,
            scorecard.Context,
            rowKey,
            row => StorageKeys.StrategyByContextRow(StrategyEntities.ToScorecard(row)),
            (partition, key) => new TableEntity(partition, key) { ["i"] = scorecard.StrategyId.ToString(), ["ch"] = scorecard.Context.Hash },
            cancellationToken);
    }

    public Task<Page<StrategyScorecard>> ListByContextAsync(ContextDimension dimension, string tag, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return ContextProjection.ReadAsync(
            _tables.ByContext,
            StorageKeys.ContextTagPartition(dimension, tag),
            StorageKeys.StrategyByContextPrefix,
            limit,
            continuationToken,
            async (row, ct) => (await GetScorecardAsync(Values.Id(row, "i"), Values.String(row, "ch"), ct))?.Value,
            StorageKeys.StrategyByContextRow,
            cancellationToken);
    }
}
