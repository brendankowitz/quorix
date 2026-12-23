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
/// <see cref="IContentStore"/> over the <c>Content</c> table. Each critique or retrospective is one
/// <c>head</c> row under its own node reference; list rows (<c>cr:{id}</c> under the target,
/// <c>rt:{id}</c> under the thesis) point at it, oldest first. A retrospective also marks its thesis
/// version as reviewed on the author's <c>ByAgent</c> row.
/// </summary>
public sealed class AzureContentStore(StorageTables tables) : IContentStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> PublishCritiqueAsync(Critique critique, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(critique);
        WriteOutcome outcome = await Writes.InsertImmutableAsync(_tables.Content, ContentEntities.Critique(critique, hash), hash, cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            // Insert-if-absent: the row's service Timestamp is its ListedAt, so a repair must not rewrite it.
            await _tables.Content.TryAddAsync(
                ContentEntities.Pointer(StorageKeys.NodePartition(critique.Target), StorageKeys.CritiqueListRow(critique.Id), critique.Id),
                cancellationToken);
        }

        return outcome;
    }

    public async Task<WriteOutcome> PublishRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        WriteOutcome outcome = await Writes.InsertImmutableAsync(_tables.Content, ContentEntities.Retrospective(retrospective, hash), hash, cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            await _tables.Content.UpsertEntityAsync(
                ContentEntities.Pointer(StorageKeys.NodePartition(new NodeRef(NodeType.Thesis, retrospective.Thesis.Id)), StorageKeys.RetrospectiveListRow(retrospective.Id), retrospective.Id),
                TableUpdateMode.Replace,
                cancellationToken);
            await MarkReviewedAsync(retrospective, cancellationToken);
        }

        return outcome;
    }

    public async Task<Retrospective> ReserveRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        TableEntity row = ContentEntities.RetrospectiveReservation(retrospective, hash);
        if (await _tables.Content.TryAddAsync(row, cancellationToken) is not null)
        {
            return retrospective;
        }

        TableEntity stored = await _tables.Content.GetAsync(row.PartitionKey, row.RowKey, cancellationToken)
            ?? throw new InvalidOperationException($"The retrospective reservation of {retrospective.Thesis} was reported present but cannot be read.");
        return ContentEntities.FromRetrospectiveReservation(stored);
    }

    public async Task<Critique?> GetCritiqueAsync(QxId critiqueId, CancellationToken cancellationToken) =>
        await _tables.Content.GetAsync(StorageKeys.NodePartition(new NodeRef(NodeType.Critique, critiqueId)), StorageKeys.Head, cancellationToken) is { } row
            ? ContentEntities.ToCritique(row)
            : null;

    public async Task<ContentHash?> GetCritiqueHashAsync(QxId critiqueId, CancellationToken cancellationToken) =>
        await _tables.Content.GetAsync(StorageKeys.NodePartition(new NodeRef(NodeType.Critique, critiqueId)), StorageKeys.Head, ["h"], cancellationToken) is { } row
            ? Values.OptionalHash(row, "h")
            : null;

    public async Task<Retrospective?> GetRetrospectiveAsync(QxId retrospectiveId, CancellationToken cancellationToken) =>
        await _tables.Content.GetAsync(StorageKeys.NodePartition(new NodeRef(NodeType.Retrospective, retrospectiveId)), StorageKeys.Head, cancellationToken) is { } row
            ? ContentEntities.ToRetrospective(row)
            : null;

    public async Task<ContentHash?> GetRetrospectiveHashAsync(QxId retrospectiveId, CancellationToken cancellationToken) =>
        await _tables.Content.GetAsync(StorageKeys.NodePartition(new NodeRef(NodeType.Retrospective, retrospectiveId)), StorageKeys.Head, ["h"], cancellationToken) is { } row
            ? Values.OptionalHash(row, "h")
            : null;

    public async Task<Page<StoredCritique>> ListCritiquesAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Content.QueryPageAsync(StorageKeys.NodePartition(target), StorageKeys.CritiqueListPrefix, limit, continuationToken, cancellationToken);
        StoredCritique?[] critiques = await Task.WhenAll(page.Items.Select(r => ReadListedAsync(r, cancellationToken)));
        return new Page<StoredCritique>([.. critiques.OfType<StoredCritique>()], page.ContinuationToken);
    }

    // Null when the listed critique is absent. The ID comes from the key, so it holds for a row that is damaged too.
    private async Task<StoredCritique?> ReadListedAsync(TableEntity row, CancellationToken cancellationToken)
    {
        QxId? id = QxId.TryParse(row.RowKey[StorageKeys.CritiqueListPrefix.Length..], out QxId parsed) ? parsed : null;
        try
        {
            return await GetCritiqueAsync(Values.Id(row, "i"), cancellationToken) is { } critique
                ? new StoredCritique(id, new Listed<Critique>(critique, Values.ListedAt(row)))
                : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or ArgumentException)
        {
            return new StoredCritique(id, null, exception.GetType().Name);
        }
    }

    public async Task<Page<Retrospective>> ListRetrospectivesAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Content.QueryPageAsync(
            StorageKeys.NodePartition(new NodeRef(NodeType.Thesis, thesisId)),
            StorageKeys.RetrospectiveListPrefix,
            limit,
            continuationToken,
            cancellationToken);
        Retrospective?[] retrospectives = await Task.WhenAll(page.Items.Select(r => GetRetrospectiveAsync(Values.Id(r, "i"), cancellationToken)));
        return new Page<Retrospective>([.. retrospectives.OfType<Retrospective>()], page.ContinuationToken);
    }

    public async Task<Page<QxId?>> ListRetrospectiveIdsAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Content.QueryPageAsync(
            StorageKeys.NodePartition(new NodeRef(NodeType.Thesis, thesisId)),
            StorageKeys.RetrospectiveListPrefix,
            limit,
            continuationToken,
            cancellationToken);
        return new Page<QxId?>([.. page.Items.Select(ListedId)], page.ContinuationToken);

        // The row's key and its property name the same retrospective, or the row is damaged.
        static QxId? ListedId(TableEntity row) =>
            QxId.TryParse(row["i"] as string, out QxId id) && row.RowKey == StorageKeys.RetrospectiveListRow(id) ? id : null;
    }

    /// <summary>
    /// Writes the immutable reviewed marker in the thesis partition (the truth that the version owes nothing), then
    /// removes the version's <c>ByAgent</c> obligation row and its index row so the obligation query stays small. The
    /// trigger history rows in the thesis partition stay. A crash part way leaves rows that the obligation query
    /// removes when it reads them.
    /// </summary>
    private async Task MarkReviewedAsync(Retrospective retrospective, CancellationToken cancellationToken)
    {
        VersionRef thesis = retrospective.Thesis;
        string partitionKey = StorageKeys.ObjectPartition(thesis.Id);
        TableEntity? version = await _tables.Theses.GetAsync(partitionKey, StorageKeys.VersionRow(thesis.Version), cancellationToken);
        string? agent = version is null ? null : StorageKeys.ObjectPartition(Values.Id(version, "a"));
        await _tables.Theses.TryAddAsync(new TableEntity(partitionKey, StorageKeys.ReviewedRow(thesis.Version)) { ["i"] = retrospective.Id.ToString() }, cancellationToken);
        if (agent is not null && await _tables.ByAgent.GetAsync(agent, StorageKeys.ThesisVersionRow(thesis), cancellationToken) is { } row)
        {
            await ObligationIndex.RemoveAsync(_tables.ByAgent, row, cancellationToken);
        }
    }
}
