// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IJobCheckpointStore"/> in the <c>Jobs</c> table: partition <c>checkpoint</c>, one row per job with
/// its saved position (<c>p</c>, absent at the start of a walk).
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
}
