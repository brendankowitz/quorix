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

    public static AzureStorageOptions AzureOptions(IConfiguration configuration)
    {
        AzureStorageOptions options = configuration.GetSection(AzureStorageOptions.SectionName).Get<AzureStorageOptions>() ?? new AzureStorageOptions();
        string? tables = configuration.GetConnectionString("tables");
        if (string.IsNullOrWhiteSpace(tables))
        {
            return options;
        }

        if (Uri.TryCreate(tables, UriKind.Absolute, out Uri? tableUri) && tableUri.Scheme == Uri.UriSchemeHttps)
        {
            return options with
            {
                ConnectionString = null,
                TableServiceUri = tableUri,
                // Missing or malformed URIs stay null: creating the clients then fails inside the storage
                // startup's retry loop, so the host still starts and only readiness reports it.
                BlobServiceUri = HttpsUri(configuration.GetConnectionString("blobs")),
                QueueServiceUri = HttpsUri(configuration.GetConnectionString("queues")),
                ManagedIdentityClientId = options.ManagedIdentityClientId ?? configuration["AZURE_CLIENT_ID"],
            };
        }

        // Aspire hands each resource its own Azurite connection string; one covers all three services.
        return options with { ConnectionString = tables };
    }

    private static Uri? HttpsUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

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
