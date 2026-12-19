// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Configuration;
using Quorix.DataLayer.AzureStorage;
using Quorix.Workers.Configuration;
using Quorix.Workers.Registrations;

namespace Quorix.Workers.Tests.Registrations;

public sealed class StorageRegistrationTests
{
    [Fact]
    public void GivenTheContainerAppsEnvironment_WhenStorageIsChosen_ThenItIsAzureOverTheServiceEndpointsWithTheManagedIdentity()
    {
        // Arrange: what infra/main.bicep gives both apps.
        IConfiguration configuration = Configuration(new()
        {
            ["ConnectionStrings:tables"] = "https://acct.table.core.windows.net",
            ["ConnectionStrings:blobs"] = "https://acct.blob.core.windows.net",
            ["ConnectionStrings:queues"] = "https://acct.queue.core.windows.net",
            ["AZURE_CLIENT_ID"] = "client-id",
        });

        // Act
        bool azure = StorageRegistration.UsesAzure(configuration, new WorkerOptions());
        AzureStorageOptions options = StorageRegistration.AzureOptions(configuration);

        // Assert
        azure.ShouldBeTrue();
        options.ConnectionString.ShouldBeNull();
        options.QueueServiceUri.ShouldBe(new Uri("https://acct.queue.core.windows.net"));
        options.ManagedIdentityClientId.ShouldBe("client-id");
    }

    [Fact]
    public void GivenNoStorageSettings_WhenStorageIsChosen_ThenTheHostRefusesToStart() =>
        Should.Throw<InvalidOperationException>(() => StorageRegistration.UsesAzure(Configuration([]), new WorkerOptions()))
            .Message.ShouldContain("ConnectionStrings:tables");

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
