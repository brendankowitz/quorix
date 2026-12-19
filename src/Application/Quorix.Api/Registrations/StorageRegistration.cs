// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.DataLayer.AzureStorage;
using Quorix.DataLayer.InMemory;
using Quorix.Domain.Storage;

namespace Quorix.Api.Registrations;

/// <summary>Which storage the host uses, decided once at startup.</summary>
public enum StorageMode
{
    /// <summary>Nothing configured: storage-backed requests are refused with 503; health stays up.</summary>
    None = 0,
    Azure = 1,
    InMemory = 2,
}

/// <summary>
/// Chooses and registers storage. Azure when <c>Api:Storage</c> is <c>Azure</c> or the Aspire/Container
/// Apps connection strings exist: a <c>ConnectionStrings:tables</c> value that is an https URI means the
/// three service endpoints with managed identity (<c>AZURE_CLIENT_ID</c> names the user-assigned
/// identity); anything else is a connection string (Azurite). InMemory when asked for, or in Development
/// with nothing configured. Otherwise nothing, and requests that need storage get 503.
/// </summary>
internal static class StorageRegistration
{
    public static StorageMode Choose(IConfiguration configuration, ApiOptions api, bool isDevelopment)
    {
        if (string.Equals(api.Storage, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            return StorageMode.InMemory;
        }

        if (string.Equals(api.Storage, "Azure", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(configuration.GetConnectionString("tables"))
            || configuration.GetSection(AzureStorageOptions.SectionName).Exists())
        {
            return StorageMode.Azure;
        }

        return isDevelopment ? StorageMode.InMemory : StorageMode.None;
    }

    public static AzureStorageOptions AzureOptions(IConfiguration configuration) =>
        (configuration.GetSection(AzureStorageOptions.SectionName).Get<AzureStorageOptions>() ?? new AzureStorageOptions())
            .WithServiceConnections(
                configuration.GetConnectionString("tables"),
                configuration.GetConnectionString("blobs"),
                configuration.GetConnectionString("queues"),
                configuration["AZURE_CLIENT_ID"]);

    public static ContainerBuilder AddStorage(this ContainerBuilder builder, StorageMode mode, IConfiguration configuration)
    {
        switch (mode)
        {
            case StorageMode.Azure:
                builder.RegisterModule(new AzureStorageModule(AzureOptions(configuration)));
                break;
            case StorageMode.InMemory:
                builder.RegisterModule<InMemoryStorageModule>();
                break;
            default:
                foreach (Type port in typeof(IAgentStore).Assembly.GetTypes().Where(t => t.IsInterface && t.Namespace == typeof(IAgentStore).Namespace))
                {
                    builder.Register<object>(_ => throw new ServiceNotConfiguredException("Storage is not configured for this deployment.")).As(port);
                }

                break;
        }

        return builder;
    }
}
