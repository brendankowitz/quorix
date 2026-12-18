// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Aspire.Hosting.Azure;

// Local orchestration: one Azure Storage account (Azurite in a container) shared by the API and workers.
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<AzureStorageResource> storage = builder.AddAzureStorage("storage")
    .RunAsEmulator();

IResourceBuilder<AzureTableStorageResource> tables = storage.AddTables("tables");
IResourceBuilder<AzureBlobStorageResource> blobs = storage.AddBlobs("blobs");
IResourceBuilder<AzureQueueStorageResource> queues = storage.AddQueues("queues");

builder.AddDotnetProject("api", "../../Application/Quorix.Api/Quorix.Api.csproj")
    .WithReference(tables)
    .WithReference(blobs)
    .WithReference(queues)
    .WaitFor(storage)
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("workers", "../../Application/Quorix.Workers/Quorix.Workers.csproj")
    .WithReference(tables)
    .WithReference(blobs)
    .WithReference(queues)
    .WaitFor(storage);

await builder.Build().RunAsync();
