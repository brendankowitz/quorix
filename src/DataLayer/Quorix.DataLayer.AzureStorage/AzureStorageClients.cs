// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;

namespace Quorix.DataLayer.AzureStorage;

/// <summary>The three service clients of one storage account, built from <see cref="AzureStorageOptions"/>.</summary>
public sealed record AzureStorageClients(TableServiceClient Tables, BlobServiceClient Blobs, QueueServiceClient Queues)
{
    /// <summary>
    /// Builds the clients from a connection string when one is set (Azurite), otherwise from the service
    /// URIs with <paramref name="credential"/>, by default <see cref="DefaultCredential"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Neither a connection string nor all three URIs are configured, or the connection string does not
    /// parse. The message never quotes the connection string, which may hold an account key.
    /// </exception>
    public static AzureStorageClients Create(AzureStorageOptions options, TokenCredential? credential = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            try
            {
                return new AzureStorageClients(
                    new TableServiceClient(options.ConnectionString),
                    new BlobServiceClient(options.ConnectionString),
                    new QueueServiceClient(options.ConnectionString));
            }
            catch (Exception exception) when (exception is FormatException or InvalidOperationException or ArgumentException)
            {
                // The SDKs quote parts of the string in their messages; neither it nor the inner exception is kept.
                throw new InvalidOperationException(
                    $"{AzureStorageOptions.SectionName}:ConnectionString is not a valid storage connection string ({exception.GetType().Name}); the value is not shown.");
            }
        }

        if (options.TableServiceUri is null || options.BlobServiceUri is null || options.QueueServiceUri is null)
        {
            throw new InvalidOperationException(
                $"Configure {AzureStorageOptions.SectionName}:ConnectionString (for Azurite, UseDevelopmentStorage=true) or all three https service URIs for managed identity: "
                + $"{AzureStorageOptions.SectionName}:TableServiceUri, BlobServiceUri and QueueServiceUri, or ConnectionStrings:tables, blobs and queues.");
        }

        credential ??= DefaultCredential(options);
        return new AzureStorageClients(
            new TableServiceClient(options.TableServiceUri, credential),
            new BlobServiceClient(options.BlobServiceUri, credential),
            new QueueServiceClient(options.QueueServiceUri, credential));
    }

    /// <summary>
    /// The production credential is managed identity only (the Container App's system-assigned identity, or
    /// the user-assigned one named by <see cref="AzureStorageOptions.ManagedIdentityClientId"/>): no
    /// environment-variable secrets, no developer sign-ins. <see cref="AzureStorageOptions.UseDeveloperCredentials"/>
    /// switches to the developer chain (Azure CLI, Visual Studio and the like) for local runs against a real account.
    /// </summary>
    public static TokenCredential DefaultCredential(AzureStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.UseDeveloperCredentials)
        {
            return new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ExcludeEnvironmentCredential = true,
                ExcludeManagedIdentityCredential = true,
                ExcludeWorkloadIdentityCredential = true,
            });
        }

        return new ManagedIdentityCredential(string.IsNullOrWhiteSpace(options.ManagedIdentityClientId)
            ? ManagedIdentityId.SystemAssigned
            : ManagedIdentityId.FromUserAssignedClientId(options.ManagedIdentityClientId));
    }
}
