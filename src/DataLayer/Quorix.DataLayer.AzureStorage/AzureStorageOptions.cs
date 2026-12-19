// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.AzureStorage;

/// <summary>
/// Where the storage account is and how resources are named. Set either <see cref="ConnectionString"/>
/// (Azurite in development: <c>UseDevelopmentStorage=true</c>) or the three service URIs, which use
/// managed identity (production; see <see cref="AzureStorageClients.DefaultCredential"/>). Never put an
/// account key in source.
/// </summary>
public sealed record AzureStorageOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Storage";

    /// <summary>A storage connection string; when set, the service URIs are ignored.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>Table service endpoint, for example <c>https://acct.table.core.windows.net</c>.</summary>
    public Uri? TableServiceUri { get; init; }

    /// <summary>Blob service endpoint.</summary>
    public Uri? BlobServiceUri { get; init; }

    /// <summary>Queue service endpoint.</summary>
    public Uri? QueueServiceUri { get; init; }

    /// <summary>Client ID of a user-assigned managed identity; empty for the system-assigned identity.</summary>
    public string? ManagedIdentityClientId { get; init; }

    /// <summary>
    /// Local development only: authenticate to the service URIs with the developer chain (Azure CLI,
    /// Visual Studio and the like) instead of managed identity. Off by default.
    /// </summary>
    public bool UseDeveloperCredentials { get; init; }

    /// <summary>
    /// Prepended to every table name and (lower-cased) to every queue and container name, so several
    /// environments or test runs can share one account. Letters and digits, starting with a letter; empty by default.
    /// </summary>
    public string ResourcePrefix { get; init; } = string.Empty;

    /// <summary>Name of the accepted-writes queue (before the prefix).</summary>
    public string AcceptedQueueName { get; init; } = "accepted";

    /// <summary>Name of the visibility-recompute queue (before the prefix).</summary>
    public string VisibilityQueueName { get; init; } = "visibility";

    /// <summary>Name of the transparency-log container (before the prefix).</summary>
    public string TransparencyLogContainerName { get; init; } = "transparency-log";

    /// <summary>Deliveries after which a queue message moves to the poison queue.</summary>
    public int MaxDequeueCount { get; init; } = 5;

    /// <summary>The accepted queue's full name.</summary>
    public string AcceptedQueue => ResourcePrefix.ToLowerInvariant() + AcceptedQueueName;

    /// <summary>The accepted poison queue's full name.</summary>
    public string AcceptedPoisonQueue => AcceptedQueue + "-poison";

    /// <summary>The visibility queue's full name.</summary>
    public string VisibilityQueue => ResourcePrefix.ToLowerInvariant() + VisibilityQueueName;

    /// <summary>The visibility poison queue's full name.</summary>
    public string VisibilityPoisonQueue => VisibilityQueue + "-poison";

    /// <summary>The transparency-log container's full name.</summary>
    public string TransparencyLogContainer => ResourcePrefix.ToLowerInvariant() + TransparencyLogContainerName;
}
