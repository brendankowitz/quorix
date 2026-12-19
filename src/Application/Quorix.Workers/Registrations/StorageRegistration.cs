// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.DataLayer.AzureStorage;
using Quorix.DataLayer.InMemory;
using Quorix.Workers.Configuration;

namespace Quorix.Workers.Registrations;

/// <summary>
/// Registers the storage the API uses, read from the same settings: the Aspire or Container Apps connection
/// strings (<c>ConnectionStrings:tables</c>, <c>blobs</c>, <c>queues</c>; an https table URI means managed
/// identity, named by <c>AZURE_CLIENT_ID</c>) or the <c>Storage</c> section. In-memory storage only when
/// asked for (tests). Nothing configured is a startup error.
/// </summary>
public static class StorageRegistration
{
    public static bool UsesAzure(IConfiguration configuration, WorkerOptions workers)
    {
        if (string.Equals(workers.Storage, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(workers.Storage, "Azure", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(configuration.GetConnectionString("tables"))
            || configuration.GetSection(AzureStorageOptions.SectionName).Exists()
                ? true
                : throw new InvalidOperationException(
                    "Storage is not configured: set ConnectionStrings:tables (with blobs and queues), the Storage section, or Workers:Storage=InMemory.");
    }

    public static AzureStorageOptions AzureOptions(IConfiguration configuration) =>
        (configuration.GetSection(AzureStorageOptions.SectionName).Get<AzureStorageOptions>() ?? new AzureStorageOptions())
            .WithServiceConnections(
                configuration.GetConnectionString("tables"),
                configuration.GetConnectionString("blobs"),
                configuration.GetConnectionString("queues"),
                configuration["AZURE_CLIENT_ID"]);

    public static ContainerBuilder AddStorage(this ContainerBuilder builder, bool azure, AzureStorageOptions azureOptions)
    {
        if (azure)
        {
            builder.RegisterModule(new AzureStorageModule(azureOptions));
        }
        else
        {
            builder.RegisterModule<InMemoryStorageModule>();
        }

        return builder;
    }
}
