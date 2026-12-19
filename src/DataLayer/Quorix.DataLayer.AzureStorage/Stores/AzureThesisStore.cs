// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IThesisStore"/> over the <c>Theses</c> table (home partition per thesis) with the
/// <c>ByAgent</c> and <c>ByInstrument</c> projections.
/// </summary>
/// <remarks>
/// A version, its claims and the head are one transaction. The projection rows are written after it and
/// again on every replay, so a crash between the two is healed by the accepted-queue redelivery.
/// <c>ByAgent</c> also holds one <c>tv:</c> row per version with its expiry (<c>x</c>), the earliest
/// supported kill verdict (<c>k</c>) and whether a retrospective exists (<c>r</c>), which answers
/// <see cref="ListAwaitingRetrospectiveAsync"/> with one partition query.
/// </remarks>
public sealed class AzureThesisStore(StorageTables tables) : IThesisStore
{
    /// <summary>The batch takes 100 entities: the version row, the head and at most 98 claims.</summary>
    public const int MaxClaimsPerBatch = TableBatch.MaxEntities - 2;

    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> PublishAsync(Thesis thesis, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        if (thesis.Claims.Length > MaxClaimsPerBatch)
        {
            throw new ArgumentException($"A thesis version is written in one batch of at most {MaxClaimsPerBatch} claims; it has {thesis.Claims.Length}.", nameof(thesis));
        }

        WriteOutcome outcome = await Writes.PublishVersionAsync(
            _tables.Theses,
            ThesisEntities.Version(thesis, hash),
            [.. ThesisEntities.Claims(thesis)],
            thesis.Version,
            hash,
            cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            await ProjectAsync(thesis, cancellationToken);
        }

        return outcome;
    }

    public async Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        string partitionKey = StorageKeys.ObjectPartition(thesisId);
        if (version is null)
        {
            TableEntity? head = await _tables.Theses.GetAsync(partitionKey, StorageKeys.Head, cancellationToken);
            if (head is null)
            {
                return null;
            }

            version = ThesisEntities.HeadVersion(head);
        }

        string versionRow = StorageKeys.VersionRow(version.Value);
        List<TableEntity> rows = await _tables.Theses.QueryPrefixAsync(partitionKey, versionRow, cancellationToken);
        TableEntity? row = rows.Find(r => r.RowKey == versionRow);
        if (row is null)
        {
            return null;
        }

        string claimPrefix = StorageKeys.VersionRow(version.Value) + ":claim:";
        return ThesisEntities.ToThesis(row, rows.Where(r => r.RowKey.StartsWith(claimPrefix, StringComparison.Ordinal)));
    }

    public Task<Page<Listed<Thesis>>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListLatestAsync(_tables.ByAgent, StorageKeys.ObjectPartition(agentId), limit, continuationToken, cancellationToken);

    public Task<Page<Listed<Thesis>>> ListByInstrumentAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListLatestAsync(_tables.ByInstrument, StorageKeys.InstrumentPartition(instrument), limit, continuationToken, cancellationToken);

    public async Task<IReadOnlyList<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        List<TableEntity> all = await _tables.ByAgent.QueryPrefixAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.ThesisVersionPrefix, cancellationToken);
        Dictionary<string, DateTimeOffset> listed = all
            .Where(r => r.RowKey.EndsWith(StorageKeys.ThesisVersionListedSuffix, StringComparison.Ordinal))
            .ToDictionary(r => r.RowKey[..^StorageKeys.ThesisVersionListedSuffix.Length], Values.ListedAt, StringComparer.Ordinal);
        List<RetrospectiveDue> due = [];
        foreach (TableEntity row in all.Where(r => !r.RowKey.EndsWith(StorageKeys.ThesisVersionListedSuffix, StringComparison.Ordinal)))
        {
            VersionRef thesis = Values.Version(row, "th");
            List<RetrospectiveDue> triggers = [];
            AddTrigger(triggers, thesis, RetroTrigger.Expiry, Values.OptionalTime(row, "x"), asOf);
            AddTrigger(triggers, thesis, RetroTrigger.KillCriterionMet, Values.OptionalTime(row, "k"), asOf);
            AddTrigger(triggers, thesis, RetroTrigger.Exit, Values.OptionalTime(row, "e"), asOf);
            if (triggers.Count == 0)
            {
                continue;
            }

            // A projection racing the retrospective can re-create the row after MarkReviewed removed it:
            // the immutable reviewed marker in the thesis partition is the truth, so repair here.
            if (await IsReviewedAsync(thesis, cancellationToken))
            {
                await _tables.ByAgent.DeleteIfExistsAsync(row.PartitionKey, row.RowKey, cancellationToken);
                await _tables.ByAgent.DeleteIfExistsAsync(row.PartitionKey, row.RowKey + StorageKeys.ThesisVersionListedSuffix, cancellationToken);
                continue;
            }

            due.Add(triggers.OrderBy(t => t.OwedSince).ThenBy(t => t.Trigger).First() with { ListedAt = listed.TryGetValue(row.RowKey, out DateTimeOffset at) ? at : null });
        }

        return [.. due.OrderBy(d => d.OwedSince).ThenBy(d => d.Thesis.Id).ThenBy(d => d.Thesis.Version)];
    }

    public async Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await VersionRowsAsync(thesis, cancellationToken);
        TableEntity version = rows.Find(r => r.RowKey == StorageKeys.VersionRow(thesis.Version))
            ?? throw new ArgumentException($"Thesis version {thesis} is not stored.", nameof(thesis));
        if (rows.Exists(r => r.RowKey == StorageKeys.ReviewedRow(thesis.Version)))
        {
            return;
        }

        await MergeEarliestAsync(thesis, Values.Id(version, "a"), "e", Values.Ticks(at), cancellationToken);
    }

    public async Task<bool> TryStampEntryAsync(VersionRef thesis, PriceObservation entry, CancellationToken cancellationToken) =>
        await _tables.Theses.TryAddAsync(ThesisEntities.Entry(thesis, entry), cancellationToken) is not null;

    public async Task<PriceObservation?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.EntryRow(thesis.Version), cancellationToken) is { } row
            ? ThesisEntities.ToEntry(row)
            : null;

    public async Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; record only final verdicts.", nameof(resolution));
        }

        TableEntity row = ThesisEntities.Verdict(resolution);
        bool recorded = await _tables.Theses.TryAddAsync(row, cancellationToken) is not null;
        ClaimResolution kept = recorded
            ? resolution
            : ThesisEntities.ToResolution(
                await _tables.Theses.GetAsync(row.PartitionKey, row.RowKey, cancellationToken)
                    ?? throw new InvalidOperationException($"Verdict {row.PartitionKey}/{row.RowKey} reported as existing but cannot be read."),
                resolution.Thesis);

        // Repeated on replays (recorded == false) so a crash before the projection write is healed.
        if (kept.Verdict == Verdict.Supported)
        {
            await ProjectKillAsync(kept, cancellationToken);
        }

        return recorded;
    }

    public async Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await _tables.Theses.QueryPrefixAsync(
            StorageKeys.ObjectPartition(thesis.Id),
            StorageKeys.VersionRow(thesis.Version) + ":verdict:",
            cancellationToken);
        return [.. rows.Select(r => ThesisEntities.ToResolution(r, thesis))];
    }

    public async Task<IReadOnlyList<ClaimResolution>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        // Every version's rows share the thesis partition and sort by zero-padded version, so one range query
        // from the first wanted version to the end of "v:" reads just those versions; the version and claim
        // rows it also returns are skipped (a version has at most about twenty rows).
        List<TableEntity> rows = await _tables.Theses.QueryRangeAsync(
            StorageKeys.ObjectPartition(thesisId),
            StorageKeys.VersionRow(Math.Max(1, fromVersion)),
            StorageKeys.PrefixEnd(StorageKeys.VersionRowPrefix),
            cancellationToken);
        List<ClaimResolution> found = [];
        foreach (TableEntity row in rows)
        {
            if (StorageKeys.TryParseVerdictRow(row.RowKey, out int version))
            {
                found.Add(ThesisEntities.ToResolution(row, new VersionRef(thesisId, version)));
            }
        }

        return [.. found.OrderBy(r => r.Thesis.Version)];
    }

    private async Task<Page<Listed<Thesis>>> ListLatestAsync(TableClient table, string partitionKey, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await table.QueryPageAsync(partitionKey, StorageKeys.ThesisListPrefix, limit, continuationToken, cancellationToken);
        Listed<Thesis>?[] theses = await Task.WhenAll(page.Items.Select(async r =>
            await GetAsync(Values.Id(r, "i"), null, cancellationToken) is { } thesis ? new Listed<Thesis>(thesis, Values.ListedAt(r)) : null));
        return new Page<Listed<Thesis>>([.. theses.OfType<Listed<Thesis>>()], page.ContinuationToken);
    }

    private async Task ProjectAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        string agent = StorageKeys.ObjectPartition(thesis.AgentId);
        TableEntity agentRow = new(agent, StorageKeys.ThesisListRow(thesis.Id)) { ["i"] = thesis.Id.ToString() };
        TableEntity instrumentRow = new(StorageKeys.InstrumentPartition(thesis.Instrument), StorageKeys.ThesisListRow(thesis.Id)) { ["i"] = thesis.Id.ToString() };

        // Merge, so a replay never clears the kill time or the retrospective flag already on the row.
        TableEntity versionRow = new(agent, StorageKeys.ThesisVersionRow(thesis.Ref))
        {
            ["th"] = Values.Version(thesis.Ref),
            ["x"] = Values.Ticks(thesis.ExpiresAt),
        };

        // Insert-if-absent: each listing row's service Timestamp is the thesis's ListedAt, which a revision
        // or a replay must not move (the digest orders by it).
        await Task.WhenAll(
            _tables.ByAgent.TryAddAsync(agentRow, cancellationToken),
            _tables.ByInstrument.TryAddAsync(instrumentRow, cancellationToken));
        if (!await IsReviewedAsync(thesis.Ref, cancellationToken))
        {
            await _tables.ByAgent.UpsertEntityAsync(versionRow, TableUpdateMode.Merge, cancellationToken);

            // After the row, insert-if-absent: its Timestamp is when the obligation was first readable, which
            // a repair or a later kill or exit merge (both of which move the row's own Timestamp) never moves.
            await _tables.ByAgent.TryAddAsync(new TableEntity(agent, StorageKeys.ThesisVersionListedRow(thesis.Ref)), cancellationToken);
        }
    }

    /// <summary>Records the earliest supported kill verdict on the version's <c>ByAgent</c> row.</summary>
    private async Task ProjectKillAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        string versionKey = StorageKeys.VersionRow(resolution.Thesis.Version);
        List<TableEntity> rows = await VersionRowsAsync(resolution.Thesis, cancellationToken);
        TableEntity? version = rows.Find(r => r.RowKey == versionKey);
        bool isKill = rows.Exists(r =>
            r.RowKey.StartsWith(versionKey + ":claim:", StringComparison.Ordinal)
            && r.GetString("i") == resolution.ClaimId.ToString()
            && r.GetInt32("k") == (int)ClaimKind.Kill);
        bool reviewed = rows.Exists(r => r.RowKey == StorageKeys.ReviewedRow(resolution.Thesis.Version));
        if (version is null || !isKill || reviewed)
        {
            return;
        }

        await MergeEarliestAsync(resolution.Thesis, Values.Id(version, "a"), "k", Values.Ticks(resolution.ResolvedAt), cancellationToken);
    }

    /// <summary>Sets a trigger time on the version's <c>ByAgent</c> row, keeping the earliest under concurrent writers.</summary>
    private async Task MergeEarliestAsync(VersionRef thesis, QxId agentId, string property, long ticks, CancellationToken cancellationToken)
    {
        string agent = StorageKeys.ObjectPartition(agentId);
        string rowKey = StorageKeys.ThesisVersionRow(thesis);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? row = await _tables.ByAgent.GetAsync(agent, rowKey, cancellationToken);
            if (row?.GetInt64(property) is { } existing && existing <= ticks)
            {
                return;
            }

            TableEntity update = new(agent, rowKey) { ["th"] = Values.Version(thesis), [property] = ticks };
            try
            {
                if (row is null)
                {
                    await _tables.ByAgent.AddEntityAsync(update, cancellationToken);
                }
                else
                {
                    await _tables.ByAgent.UpdateEntityAsync(update, row.ETag, TableUpdateMode.Merge, cancellationToken);
                }

                return;
            }
            catch (Azure.RequestFailedException exception) when (exception.Status is 409 or 412 && attempt < MaxAttempts)
            {
                // The row changed under us; re-read and keep the earliest time.
            }
        }
    }

    private Task<List<TableEntity>> VersionRowsAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        _tables.Theses.QueryPrefixAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.VersionRow(thesis.Version), cancellationToken);

    private async Task<bool> IsReviewedAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ReviewedRow(thesis.Version), cancellationToken) is not null;

    private static void AddTrigger(List<RetrospectiveDue> triggers, VersionRef thesis, RetroTrigger trigger, DateTimeOffset? at, DateTimeOffset asOf)
    {
        if (at is { } owedSince && owedSince <= asOf)
        {
            triggers.Add(new RetrospectiveDue(thesis, trigger, owedSince));
        }
    }
}
