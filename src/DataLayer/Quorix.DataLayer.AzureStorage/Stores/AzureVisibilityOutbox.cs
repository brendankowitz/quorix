// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IVisibilityOutbox"/> in the <c>Jobs</c> table. Partition <c>visibility</c>: one row per obligation,
/// keyed <c>{subject}|{cause subject}|{action}</c> (<c>{subject}|-</c> without a cause), holding its generation
/// <c>g</c>, when it was marked <c>t</c>, confirmed <c>c</c>, attempts <c>a</c>, next attempt <c>n</c> and the
/// cause <c>cs</c>/<c>ca</c>. Partition <c>visibility-subject</c>: one empty row per agent or owner ever marked.
/// </summary>
public sealed class AzureVisibilityOutbox(StorageTables tables) : IVisibilityOutbox
{
    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<VisibilityMark> MarkAsync(NodeRef subject, VisibilityCause? cause, bool confirmed, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (!VisibilityWork.IsWalkable(subject.Type))
        {
            throw new ArgumentException("Visibility is recomputed for owners, agents, theses and retrospectives only.", nameof(subject));
        }

        if (subject.Type is NodeType.Agent or NodeType.Owner)
        {
            await _tables.Jobs.UpsertEntityAsync(new TableEntity(StorageKeys.VisibilitySubjectPartition, StorageKeys.NodePartition(subject)), TableUpdateMode.Replace, cancellationToken);
        }

        string key = Key(subject, cause);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? existing = await _tables.Jobs.GetAsync(StorageKeys.VisibilityOutboxPartition, key, cancellationToken);
            long generation = existing?.GetInt64("g") + 1 ?? VisibilityMark.FirstGeneration();
            TableEntity row = new(StorageKeys.VisibilityOutboxPartition, key)
            {
                ["s"] = subject.ToString(),
                ["g"] = generation,
                ["t"] = Values.Ticks(at),
                ["c"] = confirmed || existing?.GetBoolean("c") == true,
                ["a"] = 0,
                ["n"] = Values.Ticks(at),
            };
            if (cause is not null)
            {
                row["cs"] = cause.Subject.ToString();
                row["ca"] = cause.ActionId.ToString();
            }

            ConditionalWriteResult written = await _tables.Jobs.SaveAsync(row, existing?.Token(), cancellationToken);
            if (written.Status == ConditionalWriteStatus.Updated)
            {
                return new VisibilityMark(subject, cause, generation);
            }
        }

        throw new InvalidOperationException($"The visibility obligation {key} kept changing while it was marked.");
    }

    public async Task<PendingVisibility?> GetAsync(NodeRef subject, VisibilityCause? cause, CancellationToken cancellationToken) =>
        await _tables.Jobs.GetAsync(StorageKeys.VisibilityOutboxPartition, Key(subject, cause), cancellationToken) is { } row
            ? ToPending(row)
            : null;

    public async Task<bool> CompleteAsync(VisibilityMark mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mark);
        string key = Key(mark.Subject, mark.Cause);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? row = await _tables.Jobs.GetAsync(StorageKeys.VisibilityOutboxPartition, key, cancellationToken);
            if (row is null || row.GetInt64("g") != mark.Generation)
            {
                return false;
            }

            try
            {
                // Conditional on the row read: a sweep attempt counted meanwhile only means reading it again.
                Azure.Response response = await _tables.Jobs.DeleteEntityAsync(StorageKeys.VisibilityOutboxPartition, key, row.ETag, cancellationToken);
                if (response.Status != 404)
                {
                    return true;
                }
            }
            catch (Azure.RequestFailedException exception) when (exception.Status is 404 or 412)
            {
            }
        }

        return false;
    }

    public async Task<bool> DeferAsync(PendingVisibility pending, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pending);
        TableEntity row = new(StorageKeys.VisibilityOutboxPartition, Key(pending.Mark.Subject, pending.Mark.Cause))
        {
            ["a"] = pending.Attempts + 1,
            ["n"] = Values.Ticks(nextAttemptAt),
        };
        try
        {
            await _tables.Jobs.UpdateEntityAsync(row, new Azure.ETag(pending.Version.Value), TableUpdateMode.Merge, cancellationToken);
            return true;
        }
        catch (Azure.RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }

    public async Task<Page<PendingVisibility>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Jobs.QueryPageAsync(StorageKeys.VisibilityOutboxPartition, null, limit, continuationToken, cancellationToken);
        return new Page<PendingVisibility>([.. page.Items.Select(ToPending)], page.ContinuationToken);
    }

    public async Task<Page<NodeRef>> ListSubjectsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Jobs.QueryPageAsync(StorageKeys.VisibilitySubjectPartition, null, limit, continuationToken, cancellationToken);
        return new Page<NodeRef>([.. page.Items.Select(row => NodeRef.Parse(row.RowKey))], page.ContinuationToken);
    }

    private static string Key(NodeRef subject, VisibilityCause? cause) =>
        cause is null ? $"{subject}|-" : $"{subject}|{cause.Subject}|{cause.ActionId}";

    private static PendingVisibility ToPending(TableEntity row)
    {
        VisibilityCause? cause = row.GetString("cs") is { } causeSubject
            ? new VisibilityCause(NodeRef.Parse(causeSubject), Values.Id(row, "ca"))
            : null;
        return new PendingVisibility(
            new VisibilityMark(NodeRef.Parse(Values.String(row, "s")), cause, Values.Long(row, "g")),
            Values.Time(row, "t"),
            Values.Bool(row, "c"),
            Values.Int(row, "a"),
            Values.Time(row, "n"),
            row.Token());
    }
}
