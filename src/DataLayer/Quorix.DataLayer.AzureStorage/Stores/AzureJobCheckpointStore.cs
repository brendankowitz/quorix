// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IJobCheckpointStore"/> in the <c>Jobs</c> table: partition <c>checkpoint</c>, one row per job with
/// its saved position (<c>p</c>, absent at the start of a walk). Partition <c>obligation:{job}</c>: one row per
/// obligation, keyed by its key, holding its value <c>v</c>.
/// </summary>
public sealed class AzureJobCheckpointStore(StorageTables tables) : IJobCheckpointStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        return await _tables.Jobs.GetAsync(StorageKeys.CheckpointPartition, job, cancellationToken) is { } row
            ? new Versioned<string?>(row.GetString("p"), row.Token())
            : null;
    }

    public Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        TableEntity row = new(StorageKeys.CheckpointPartition, job);
        if (position is not null)
        {
            row["p"] = position;
        }

        return _tables.Jobs.SaveAsync(row, expected, cancellationToken);
    }

    public async Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(obligation);
        TableEntity row = new(StorageKeys.JobObligationPartition(job), obligation.Key) { ["v"] = obligation.Value };
        Azure.Response response = await _tables.Jobs.UpsertEntityAsync(row, TableUpdateMode.Replace, cancellationToken);
        return response.Headers.ETag is { } etag ? new VersionToken(etag.ToString()) : throw new InvalidOperationException("The table service returned no ETag.");
    }

    public async Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        Page<TableEntity> page = await _tables.Jobs.QueryPageAsync(StorageKeys.JobObligationPartition(job), null, limit, continuationToken, cancellationToken);
        return new Page<Versioned<JobObligation>>(
            [.. page.Items.Select(row => new Versioned<JobObligation>(new JobObligation(row.RowKey, row.GetString("v") ?? string.Empty), row.Token()))],
            page.ContinuationToken);
    }

    public async Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        try
        {
            // The SDK answers a delete of an absent entity with its 404 response instead of throwing.
            Azure.Response response = await _tables.Jobs.DeleteEntityAsync(StorageKeys.JobObligationPartition(job), key, new Azure.ETag(expected.Value), cancellationToken);
            return response.Status != 404;
        }
        catch (Azure.RequestFailedException exception) when (exception.Status is 404 or 412)
        {
            return false;
        }
    }
}
