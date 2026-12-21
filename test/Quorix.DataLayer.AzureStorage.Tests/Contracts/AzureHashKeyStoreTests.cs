// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing.Contracts;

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
}
