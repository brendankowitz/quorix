// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.AzureStorage.Tests;

public sealed class AzureStorageOptionsTests
{
    [Fact]
    public void GivenHttpsServiceEndpoints_WhenApplied_ThenTheyAreUsedWithTheManagedIdentityAndNoConnectionString()
    {
        // Arrange
        AzureStorageOptions options = new() { ConnectionString = "UseDevelopmentStorage=true" };

        // Act
        AzureStorageOptions applied = options.WithServiceConnections(
            "https://acct.table.core.windows.net", "https://acct.blob.core.windows.net", "https://acct.queue.core.windows.net", "client-id");

        // Assert
        applied.ConnectionString.ShouldBeNull();
        applied.TableServiceUri.ShouldBe(new Uri("https://acct.table.core.windows.net"));
        applied.BlobServiceUri.ShouldBe(new Uri("https://acct.blob.core.windows.net"));
        applied.QueueServiceUri.ShouldBe(new Uri("https://acct.queue.core.windows.net"));
        applied.ManagedIdentityClientId.ShouldBe("client-id");
    }

    [Fact]
    public void GivenAnIdentityAlreadyConfiguredAndAnHttpBlobEndpoint_WhenApplied_ThenTheConfiguredIdentityWinsAndTheBlobEndpointIsLeftUnset()
    {
        // Arrange
        AzureStorageOptions options = new() { ManagedIdentityClientId = "configured" };

        // Act
        AzureStorageOptions applied = options.WithServiceConnections("https://acct.table.core.windows.net", "http://acct.blob.core.windows.net", null, "from-environment");

        // Assert
        applied.ManagedIdentityClientId.ShouldBe("configured");
        applied.BlobServiceUri.ShouldBeNull();
        applied.QueueServiceUri.ShouldBeNull();
    }

    [Fact]
    public void GivenAConnectionStringOrNothing_WhenApplied_ThenTheConnectionStringIsUsedOrTheOptionsAreUnchanged()
    {
        // Arrange
        AzureStorageOptions options = new() { ResourcePrefix = "dev" };

        // Act
        AzureStorageOptions azurite = options.WithServiceConnections("UseDevelopmentStorage=true", null, null, null);
        AzureStorageOptions unchanged = options.WithServiceConnections(" ", "https://acct.blob.core.windows.net", null, "id");

        // Assert
        azurite.ShouldBe(options with { ConnectionString = "UseDevelopmentStorage=true" });
        unchanged.ShouldBeSameAs(options);
    }
}
