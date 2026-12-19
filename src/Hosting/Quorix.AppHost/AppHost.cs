// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Aspire.Hosting.Azure;
using Aspire.Hosting.Dotnet;

// Local orchestration: one Azure Storage account (Azurite in a container) shared by the API and workers,
// and the Next.js web front end pointed at the API. Local development only: the deploy pipeline builds and
// deploys from infra/main.bicep and does not use this AppHost.
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<AzureStorageResource> storage = builder.AddAzureStorage("storage")
    .RunAsEmulator();

IResourceBuilder<AzureTableStorageResource> tables = storage.AddTables("tables");
IResourceBuilder<AzureBlobStorageResource> blobs = storage.AddBlobs("blobs");
IResourceBuilder<AzureQueueStorageResource> queues = storage.AddQueues("queues");

IResourceBuilder<DotnetProjectResource> api = builder.AddDotnetProject("api", "../../Application/Quorix.Api/Quorix.Api.csproj")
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

// `next dev` from web/; the web reads QUORIX_API_URL (empty would mean fixture mode).
builder.AddNextJsApp("web", "../../../web", runScriptName: "dev")
    .WithEnvironment("QUORIX_API_URL", api.GetEndpoint("http"))
    .WaitFor(api);

await builder.Build().RunAsync();
