// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.DataLayer.Testing.Contracts;

namespace Quorix.DataLayer.AzureStorage.Tests.Contracts;

/// <summary>Each test has <c>Jobs</c> and <c>Aggregates</c> tables of its own: clearing deletes every aggregate row.</summary>
public sealed class AzureMaintenanceStoreTests(AzuriteFixture fixture) : MaintenanceStoreContract, IAsyncDisposable
{
    private readonly List<TableClient> _created = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenPausesSetByABuildThatGivesThemNoId_WhenEachIsRead_ThenEachHasAnIdOfItsOwnThatStaysWhilePublishingIsPaused()
    {
        // Arrange
        MaintenanceStores stores = await OwnStorageAsync();
        TableClient jobs = _created[0];

        // Act: such a build writes the row with its time alone, over whatever is there.
        await PauseWithoutIdAsync();
        string? first = await stores.Maintenance.GetPublishingPauseAsync(Ct);
        await stores.Maintenance.SetPublishingPausedAsync(true, Ct);
        string? pausedAgain = await stores.Maintenance.GetPublishingPauseAsync(Ct);
        await stores.Maintenance.SetPublishingPausedAsync(false, Ct);
        await PauseWithoutIdAsync();
        string? second = await stores.Maintenance.GetPublishingPauseAsync(Ct);

        // Assert
        first.ShouldNotBeNullOrEmpty();
        pausedAgain.ShouldBe(first);
        second.ShouldNotBeNullOrEmpty();
        second.ShouldNotBe(first);

        async Task PauseWithoutIdAsync() =>
            await jobs.UpsertEntityAsync(new TableEntity("maintenance", "publishing") { ["t"] = 1L }, TableUpdateMode.Replace, Ct);
    }

    protected override async Task<MaintenanceStores> OwnStorageAsync()
    {
        StorageTables tables = new(fixture.Clients.Tables, fixture.Prefix + "m" + Samples.Unique(6));
        await tables.Jobs.CreateIfNotExistsAsync(TestContext.Current.CancellationToken);
        await tables.Aggregates.CreateIfNotExistsAsync(TestContext.Current.CancellationToken);
        _created.AddRange([tables.Jobs, tables.Aggregates]);
        return new MaintenanceStores(new AzureMaintenanceStore(tables), new AzureTrackRecordStore(tables), new AzureDirectionStore(tables), new AzureLearningEvidenceStore(tables));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (TableClient table in _created)
        {
            await table.DeleteAsync(CancellationToken.None);
        }
    }
}
