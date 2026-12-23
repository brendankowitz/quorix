// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing.Contracts;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests.Contracts;

public sealed class AzureHashKeyStoreTests(AzuriteFixture fixture) : HashKeyStoreContract(fixture)
{
    /// <summary>A HashKeys table of the test's own, under the run's prefix, deleted at the end of the test.</summary>
    protected override async Task<IsolatedHashKeys> CreateIsolatedAsync()
    {
        string prefix = fixture.Prefix + "i" + Guid.NewGuid().ToString("N")[..8];
        StorageTables tables = new(fixture.Clients.Tables, prefix);
        await tables.HashKeys.CreateAsync(Ct);
        return new IsolatedHashKeys(
            () => new AzureHashKeyStore(new StorageTables(fixture.Clients.Tables, prefix)),
            async () => await tables.HashKeys.DeleteAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("text")]
    public async Task GivenADamagedKeyRow_WhenTheKeyIsRead_ThenItFailsAsDamageAndTheRowIsNotReplaced(string damage)
    {
        // Arrange
        StorageTables tables = new(fixture.Clients.Tables, fixture.Prefix + "d" + Guid.NewGuid().ToString("N")[..8]);
        await tables.HashKeys.CreateAsync(Ct);
        try
        {
            TableEntity row = new("key", "2");
            if (damage != "missing")
            {
                row["k"] = damage == "short" ? new byte[5] : "text";
            }

            await tables.HashKeys.AddEntityAsync(row, Ct);
            TableEntity before = (await tables.HashKeys.GetEntityAsync<TableEntity>("key", "2", cancellationToken: Ct)).Value;

            // Act
            await Should.ThrowAsync<InvalidDataException>(() => new AzureHashKeyStore(tables).GetOrAddAsync(HashKeyPurpose.EnforcementListOrder, new byte[IHashKeyStore.KeyLength], Ct));

            // Assert
            (await tables.HashKeys.GetEntityAsync<TableEntity>("key", "2", cancellationToken: Ct)).Value.ETag.ShouldBe(before.ETag);
        }
        finally
        {
            await tables.HashKeys.DeleteAsync(CancellationToken.None);
        }
    }
}
