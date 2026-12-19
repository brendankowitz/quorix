// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Tables;

namespace Quorix.DataLayer.AzureStorage;

/// <summary>
/// Creates every table, the transparency-log container and the accepted and visibility queues (each with its poison queue)
/// if they do not exist. Idempotent; the host runs it once at startup before serving traffic. It never marks an
/// aggregate family ready: only a completed rebuild pass does (<see cref="Domain.Storage.IAggregateReadinessStore"/>).
/// </summary>
public sealed class AzureStorageInitializer(AzureStorageClients clients, StorageTables tables, AzureStorageOptions options, AzureAcceptedQueue acceptedQueue, AzureVisibilityQueue visibilityQueue)
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await tables.CreateAllAsync(cancellationToken);
        await clients.Blobs.GetBlobContainerClient(options.TransparencyLogContainer).CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await acceptedQueue.CreateIfNotExistsAsync(cancellationToken);
        await visibilityQueue.CreateIfNotExistsAsync(cancellationToken);
    }
}
