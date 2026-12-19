// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Time.Testing;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// The readiness of the aggregate families on shared storage: closed until a rebuild pass without failures completes,
/// and closed again, before anything is cleared, by a reset. Each test has tables of its own, since readiness is global.
/// </summary>
public sealed class AzureReadinessTests(AzuriteFixture fixture) : IAsyncDisposable
{
    private readonly List<TableClient> _created = [];

    private const string Job = "rebuild";

    private static readonly AggregateFamily[] Families = [AggregateFamily.TrackRecords, AggregateFamily.Directions];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenEmptyStorage_WhenAPassWithAFailureCompletes_ThenNothingOpensUntilAPassWithoutOneCompletes()
    {
        // Arrange
        StorageTables tables = await OwnTablesAsync();
        AzureAggregateReadinessStore store = new(tables);
        IReadOnlySet<AggregateFamily> fresh = await store.GetReadyAsync(Ct);
        RebuildPass pass = (await store.BeginPassAsync(Job, Samples.Now, Ct))!;

        // Act
        await store.RecordPassFailureAsync(Job, pass, Ct);
        RebuildPass resumed = (await store.BeginPassAsync(Job, Samples.Now.AddMinutes(5), Ct))!;
        bool failedProved = await store.FinishPassAsync(Job, resumed, Families, Ct);
        IReadOnlySet<AggregateFamily> afterFailure = await store.GetReadyAsync(Ct);
        RebuildPass retry = (await store.BeginPassAsync(Job, Samples.Now.AddMinutes(10), Ct))!;
        bool retryProved = await store.FinishPassAsync(Job, retry, Families, Ct);

        // Assert
        fresh.ShouldBeEmpty("shared storage starts closed, even when it holds nothing");
        resumed.ShouldBe(pass with { Failed = true }, "the failure is carried across resumptions of the pass");
        failedProved.ShouldBeFalse();
        afterFailure.ShouldBeEmpty();
        retry.Id.ShouldNotBe(pass.Id);
        retry.Failed.ShouldBeFalse();
        retryProved.ShouldBeTrue();
        (await store.GetReadyAsync(Ct)).ShouldBe(Families, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenOpenFamilies_WhenAResetRuns_ThenItClosesThemFirstRefusesPassesClearsTheAggregatesAndAnOlderPassProvesNothing()
    {
        // Arrange: open families, an aggregate row, and a pass begun before the reset.
        StorageTables tables = await OwnTablesAsync();
        AzureAggregateReadinessStore store = new(tables);
        await store.FinishPassAsync(Job, (await store.BeginPassAsync(Job, Samples.Now, Ct))!, Families, Ct);
        await tables.Aggregates.AddEntityAsync(new TableEntity("p", "r"), Ct);
        RebuildPass before = (await store.BeginPassAsync(Job, Samples.Now, Ct))!;

        // Act
        DateTimeOffset began = await store.BeginResetAsync(Samples.Now.AddMinutes(1), Ct);
        DateTimeOffset again = await store.BeginResetAsync(Samples.Now.AddMinutes(9), Ct);
        IReadOnlySet<AggregateFamily> whileResetting = await store.GetReadyAsync(Ct);
        RebuildPass? refused = await store.BeginPassAsync(Job, Samples.Now.AddMinutes(2), Ct);
        bool kept = (await tables.Aggregates.GetEntityIfExistsAsync<TableEntity>("p", "r", cancellationToken: Ct)).HasValue;
        bool cleared = false;
        for (int attempt = 0; attempt < 30 && !cleared; attempt++)
        {
            cleared = await store.ClearAggregatesAsync(Ct);
            if (!cleared)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            }
        }

        await store.EndResetAsync(Ct);
        bool olderProved = await store.FinishPassAsync(Job, before, Families, Ct);
        RebuildPass after = (await store.BeginPassAsync(Job, Samples.Now.AddMinutes(20), Ct))!;

        // Assert
        again.ShouldBe(began, "running the job again keeps the time the reset began");
        whileResetting.ShouldBeEmpty();
        refused.ShouldBeNull();
        kept.ShouldBeTrue("nothing is cleared until the job is run again after the hold");
        cleared.ShouldBeTrue();
        (await tables.Aggregates.GetEntityIfExistsAsync<TableEntity>("p", "r", cancellationToken: Ct)).HasValue.ShouldBeFalse();
        olderProved.ShouldBeFalse();
        (await store.GetReadyAsync(Ct)).ShouldBeEmpty();
        after.Id.ShouldNotBe(before.Id);
        (await store.FinishPassAsync(Job, after, Families, Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenALiveDeletionClaim_WhenAnotherExecutionClears_ThenItDeletesNothingUntilTheLeaseLapsesAndTheEpochMovesOnOnce()
    {
        // Arrange: a reset whose deletion another execution claimed just now, and an aggregate row.
        StorageTables tables = await OwnTablesAsync();
        FakeTimeProvider clock = new(Samples.Now);
        AzureAggregateReadinessStore store = new(tables, clock);
        await tables.Aggregates.AddEntityAsync(new TableEntity("p", "r"), Ct);
        await store.BeginResetAsync(Samples.Now, Ct);
        long began = await store.GetEpochAsync(Ct);
        await tables.Jobs.UpdateEntityAsync(
            new TableEntity("readiness", "state") { ["d"] = "other", ["dt"] = Samples.Now.UtcTicks }, ETag.All, TableUpdateMode.Merge, Ct);

        // Act
        bool whileClaimed = await store.ClearAggregatesAsync(Ct);
        bool kept = (await tables.Aggregates.GetEntityIfExistsAsync<TableEntity>("p", "r", cancellationToken: Ct)).HasValue;
        InvalidOperationException early = await Should.ThrowAsync<InvalidOperationException>(() => store.EndResetAsync(Ct));
        clock.Advance(AzureAggregateReadinessStore.ClaimLease);
        bool cleared = false;
        for (int attempt = 0; attempt < 30 && !cleared; attempt++)
        {
            cleared = await store.ClearAggregatesAsync(Ct);
            if (!cleared)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            }
        }

        long afterClear = await store.GetEpochAsync(Ct);
        bool again = await store.ClearAggregatesAsync(Ct);
        await store.EndResetAsync(Ct);

        // Assert
        whileClaimed.ShouldBeFalse("only the execution holding a live claim deletes");
        kept.ShouldBeTrue();
        early.Message.ShouldContain("not cleared");
        cleared.ShouldBeTrue("a claim older than the lease is taken over");
        (await tables.Aggregates.GetEntityIfExistsAsync<TableEntity>("p", "r", cancellationToken: Ct)).HasValue.ShouldBeFalse();
        afterClear.ShouldBe(began + 1, "the deletion moves the epoch on, so a mark read before it vouches for nothing");
        again.ShouldBeTrue();
        (await store.GetEpochAsync(Ct)).ShouldBe(afterClear, "a repeated clear deletes nothing and moves nothing on");
    }

    // The Jobs and Aggregates tables under a prefix of the test's own.
    private async Task<StorageTables> OwnTablesAsync()
    {
        StorageTables tables = new(fixture.Clients.Tables, fixture.Prefix + "r" + Samples.Unique(6));
        await tables.Jobs.CreateIfNotExistsAsync(Ct);
        await tables.Aggregates.CreateIfNotExistsAsync(Ct);
        _created.AddRange([tables.Jobs, tables.Aggregates]);
        return tables;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (TableClient table in _created)
        {
            await table.DeleteAsync(CancellationToken.None);
        }
    }
}
