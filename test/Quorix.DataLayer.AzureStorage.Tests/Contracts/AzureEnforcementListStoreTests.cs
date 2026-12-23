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
    [Theory]
    [InlineData("sj", "damaged")]
    [InlineData("la", "damaged")]
    [InlineData("la", -1L)]
    [InlineData("la", long.MaxValue)]
    public async Task GivenADamagedRow_WhenThePageIsListed_ThenItComesBackInPlaceWithItsTimeAndWithoutAnEntry(string property, object value)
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
                    row[property] = value;
                    await tables.EnforcementList.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);
                }
            }

            // Act
            Page<StoredEnforcementListEntry> page = await store.ListAsync(Monday, Monday.AddDays(7), 10, null, Ct);

            // Assert
            DateTimeOffset? stored = (await tables.EnforcementList.GetEntityAsync<TableEntity>(AzureEnforcementListStore.Partition, page.Items[0].Row, cancellationToken: Ct)).Value.Timestamp;
            page.Items.Select(r => (r.Place?.ListingId, r.Entry, r.ListedAt)).ShouldBe(
                [(damaged.ListingId, null, property == "la" ? stored : damaged.ListedAt), (sound.ListingId, sound, sound.ListedAt)]);
        }
        finally
        {
            await tables.EnforcementList.DeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenARowOfTheFirstBuild_WhenThePageIsListed_ThenNeitherItsOwnerNorItsTimeIsRead()
    {
        // Arrange: that build stored the owner under "o" as of its rebuild, and dated the row back to the action.
        StorageTables tables = new(fixture.Clients.Tables, "E" + Samples.Unique(10));
        await tables.EnforcementList.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureEnforcementListStore store = new(tables);
            EnforcementListEntry current = Entry(Monday.AddHours(1), Samples.NewId());
            EnforcementListEntry earlier = Entry(Monday.AddHours(2), Samples.NewId());
            await store.TryAddAsync(current, Ct);
            await tables.EnforcementList.AddEntityAsync(
                new TableEntity(AzureEnforcementListStore.Partition, OrderKeys.EnforcementList(earlier.ListingId, earlier.Tiebreak))
                {
                    ["i"] = earlier.ActionId.ToString(),
                    ["sj"] = earlier.Subject.ToString(),
                    ["st"] = (int)earlier.Step,
                    ["o"] = earlier.OwnerId.ToString(),
                    ["lt"] = Monday.AddHours(2).UtcTicks,
                },
                Ct);

            // Act
            Page<StoredEnforcementListEntry> page = await store.ListAsync(Monday, Monday.AddDays(7), 10, null, Ct);
            TableEntity written = await tables.EnforcementList.GetEntityAsync<TableEntity>(AzureEnforcementListStore.Partition, OrderKeys.EnforcementList(current.ListingId, current.Tiebreak), cancellationToken: Ct);

            // Assert
            DateTimeOffset? inserted = (await tables.EnforcementList.GetEntityAsync<TableEntity>(AzureEnforcementListStore.Partition, page.Items[0].Row, cancellationToken: Ct)).Value.Timestamp;
            page.Items.Select(r => r.Entry).ShouldBe([earlier with { OwnerId = null, ListedAt = inserted }, current]);
            written.ContainsKey("o").ShouldBeFalse();
        }
        finally
        {
            await tables.EnforcementList.DeleteAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("zzzz")]
    [InlineData("")]
    [InlineData(":0000000000000007:x")]
    public async Task GivenARowWhoseKeyIsNoPlace_WhenThePageIsListed_ThenItIsNamedByItsKeyAndTheRestIsRead(string ending)
    {
        // Arrange
        StorageTables tables = new(fixture.Clients.Tables, "E" + Samples.Unique(10));
        await tables.EnforcementList.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureEnforcementListStore store = new(tables);
            EnforcementListEntry sound = Entry(Monday.AddHours(1));
            await store.TryAddAsync(sound, Ct);
            TableEntity stored = (await tables.EnforcementList.QueryAsync<TableEntity>(cancellationToken: Ct).ToListAsync(Ct)).Single();
            string key = stored.RowKey[..12] + ending;
            await tables.EnforcementList.AddEntityAsync(new TableEntity(stored.PartitionKey, key), Ct);

            // Act
            Page<StoredEnforcementListEntry> page = await store.ListAsync(Monday, Monday.AddDays(7), 10, null, Ct);

            // Assert
            DateTimeOffset? added = (await tables.EnforcementList.GetEntityAsync<TableEntity>(stored.PartitionKey, key, cancellationToken: Ct)).Value.Timestamp;
            page.Items.ShouldBe([new(key, null, null, added), new(stored.RowKey, new EnforcementListPlace(sound.ListingId, sound.Tiebreak), sound, sound.ListedAt)], ignoreOrder: true);
        }
        finally
        {
            await tables.EnforcementList.DeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void GivenAnEntry_WhenItsKeyIsMade_ThenTheKeyHoldsNothingOfTheAction()
    {
        EnforcementListEntry entry = Entry(Monday);

        string key = OrderKeys.EnforcementList(entry.ListingId, entry.Tiebreak);

        key.ShouldBe($"{ulong.MaxValue - entry.ListingId.Value:X16}:0000000000000007");
    }
}
