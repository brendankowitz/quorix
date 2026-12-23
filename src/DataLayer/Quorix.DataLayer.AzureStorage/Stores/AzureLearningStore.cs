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
/// <see cref="ILearningStore"/> over the <c>Learnings</c> table (<c>head</c>, <c>ctx:{hash}</c> and
/// <c>ev:{retrospective}</c> per learning) with per-context states projected into <c>ByContext</c>, most
/// prominent first.
/// </summary>
public sealed class AzureLearningStore(StorageTables tables) : ILearningStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> PublishAsync(Learning learning, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        return Writes.InsertImmutableAsync(_tables.Learnings, LearningEntities.Head(learning, hash), hash, cancellationToken);
    }

    public async Task<Learning?> GetAsync(QxId learningId, CancellationToken cancellationToken) =>
        await _tables.Learnings.GetAsync(StorageKeys.ObjectPartition(learningId), StorageKeys.Head, cancellationToken) is { } row
            ? LearningEntities.ToLearning(row)
            : null;

    public async Task<ContentHash?> GetHashAsync(QxId learningId, CancellationToken cancellationToken) =>
        await _tables.Learnings.GetAsync(StorageKeys.ObjectPartition(learningId), StorageKeys.Head, ["h"], cancellationToken) is { } row
            ? Values.OptionalHash(row, "h")
            : null;

    public async Task<Page<QxId>> ListLearningIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        string filter = TableClient.CreateQueryFilter($"RowKey eq {StorageKeys.Head}");
        Page<TableEntity> page = await _tables.Learnings.QueryFilteredPageAsync(filter, "learnings\nhead", limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(r => QxId.Parse(r.PartitionKey))], page.ContinuationToken);
    }

    public async Task<Versioned<LearningContextState>?> GetStateAsync(QxId learningId, string contextHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contextHash);
        return await _tables.Learnings.GetAsync(StorageKeys.ObjectPartition(learningId), StorageKeys.ContextRow(contextHash), cancellationToken) is { } row
            ? new Versioned<LearningContextState>(LearningEntities.ToState(row), row.Token())
            : null;
    }

    public async Task<Page<LearningContextState>> ListStatesAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Learnings.QueryPageAsync(StorageKeys.ObjectPartition(learningId), StorageKeys.ContextPrefix, limit, continuationToken, cancellationToken);
        return new Page<LearningContextState>([.. page.Items.Select(LearningEntities.ToState)], page.ContinuationToken);
    }

    public Task<ConditionalWriteResult> SaveStateAsync(LearningContextState state, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        string rowKey = StorageKeys.LearningByContextRow(state);
        return ContextProjection.SaveAsync(
            _tables.Learnings,
            _tables.ByContext,
            LearningEntities.State(state),
            expected,
            state.Context,
            rowKey,
            row => StorageKeys.LearningByContextRow(LearningEntities.ToState(row)),
            (partition, key) => new TableEntity(partition, key) { ["i"] = state.LearningId.ToString(), ["ch"] = state.Context.Hash },
            cancellationToken);
    }

    public async Task<EdgeType> ReserveEvidenceStanceAsync(QxId learningId, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken)
    {
        if (stance is not (EdgeType.DerivedFrom or EdgeType.ContradictedBy))
        {
            throw new ArgumentOutOfRangeException(nameof(stance), stance, "An evidence stance is DerivedFrom or ContradictedBy.");
        }
        string partition = StorageKeys.ObjectPartition(learningId);
        string row = StorageKeys.EvidenceStanceRow(retrospectiveId);
        if (await _tables.Learnings.TryAddAsync(new TableEntity(partition, row) { ["t"] = (int)stance }, cancellationToken) is not null)
        {
            return stance;
        }

        TableEntity stored = await _tables.Learnings.GetAsync(partition, row, cancellationToken)
            ?? throw new InvalidOperationException($"The evidence stance of {retrospectiveId} for learning {learningId} was reported present but cannot be read.");
        return (EdgeType)Values.Int(stored, "t");
    }

    public Task<Page<LearningContextState>> ListByContextAsync(ContextDimension dimension, string tag, LearningStatus? status, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return ContextProjection.ReadAsync(
            _tables.ByContext,
            StorageKeys.ContextTagPartition(dimension, tag),
            status is { } s ? StorageKeys.LearningByContextPrefixFor(s) : StorageKeys.LearningByContextPrefix,
            limit,
            continuationToken,
            async (row, ct) => (await GetStateAsync(Values.Id(row, "i"), Values.String(row, "ch"), ct))?.Value,
            StorageKeys.LearningByContextRow,
            cancellationToken);
    }
}
