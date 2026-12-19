// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;

namespace Quorix.DataLayer.AzureStorage;

/// <summary>
/// Creates every table, the transparency-log container and the accepted and visibility queues (each with its poison queue)
/// if they do not exist, and marks every aggregate family ready when the account holds no data written before the
/// aggregates existed. Idempotent; the host runs it once at startup before serving traffic.
/// </summary>
public sealed class AzureStorageInitializer(AzureStorageClients clients, StorageTables tables, AzureStorageOptions options, AzureAcceptedQueue acceptedQueue, AzureVisibilityQueue visibilityQueue, AzureAggregateReadinessStore readiness)
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await tables.CreateAllAsync(cancellationToken);
        await clients.Blobs.GetBlobContainerClient(options.TransparencyLogContainer).CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await acceptedQueue.CreateIfNotExistsAsync(cancellationToken);
        await visibilityQueue.CreateIfNotExistsAsync(cancellationToken);
        await readiness.MarkReadyWhenEmptyAsync(cancellationToken);
    }
}
