// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.DataLayer.Testing.Contracts;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests.Contracts;

public sealed class AzureEnforcementListStoreTests(AzuriteFixture fixture) : EnforcementListStoreContract(fixture)
{
    [Fact]
    public async Task GivenADamagedRow_WhenThePageIsListed_ThenItComesBackInPlaceWithoutAnEntry()
    {
        // Arrange: tables of its own, so the damaged row is in no other test's listing.
        StorageTables tables = new(fixture.Clients.Tables, "E" + Samples.Unique(10));
        await tables.EnforcementList.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureEnforcementListStore store = new(tables);
            EnforcementListEntry sound = Entry(Monday.AddHours(1));
            EnforcementListEntry damaged = Entry(Monday.AddHours(2));
            await store.TryAddAsync(sound, Ct);
            await store.TryAddAsync(damaged, Ct);
            await foreach (TableEntity row in tables.EnforcementList.QueryAsync<TableEntity>(cancellationToken: Ct))
            {
                if (row.GetString("i") == damaged.ActionId.ToString())
                {
                    row["sj"] = "not-a-node";
                    await tables.EnforcementList.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);
                }
            }

            // Act
            Page<StoredEnforcementListEntry> page = await store.ListAsync(Monday, Monday.AddDays(7), 10, null, Ct);

            // Assert
            page.Items.ShouldBe([new(damaged.ListingId, null), new(sound.ListingId, sound)]);
        }
        finally
        {
            await tables.EnforcementList.DeleteAsync(CancellationToken.None);
        }
    }
}
