// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// <see cref="IMaintenanceStore"/>: a durable pause switch, and the clearing of every maintained aggregate in bounded
/// calls that leaves the switch as it was. Clearing is global, so each test runs on storage of its own.
/// </summary>
public abstract class MaintenanceStoreContract
{
    private static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The maintenance store and the aggregate stores over storage no other test uses.</summary>
    protected abstract Task<MaintenanceStores> OwnStorageAsync();

    [Fact]
    public async Task GivenFreshStorage_WhenPublishingIsPausedAndResumedTwiceEach_ThenTheSwitchFollowsTheLastCall()
    {
        // Arrange
        MaintenanceStores stores = await OwnStorageAsync();
        bool fresh = await stores.Maintenance.IsPublishingPausedAsync(Ct);

        // Act
        await stores.Maintenance.SetPublishingPausedAsync(true, Ct);
        await stores.Maintenance.SetPublishingPausedAsync(true, Ct);
        bool paused = await stores.Maintenance.IsPublishingPausedAsync(Ct);
        await stores.Maintenance.SetPublishingPausedAsync(false, Ct);
        await stores.Maintenance.SetPublishingPausedAsync(false, Ct);
        bool resumed = await stores.Maintenance.IsPublishingPausedAsync(Ct);

        // Assert
        (fresh, paused, resumed).ShouldBe((false, true, false));
    }

    [Fact]
    public async Task GivenPublishingPausedTwiceThenResumedAndPausedAgain_WhenThePauseIsRead_ThenOnlyTheLaterPauseHasAnotherId()
    {
        // Arrange
        IMaintenanceStore store = (await OwnStorageAsync()).Maintenance;
        string? fresh = await store.GetPublishingPauseAsync(Ct);

        // Act
        await store.SetPublishingPausedAsync(true, Ct);
        string? first = await store.GetPublishingPauseAsync(Ct);
        await store.SetPublishingPausedAsync(true, Ct);
        string? pausedAgain = await store.GetPublishingPauseAsync(Ct);
        await store.SetPublishingPausedAsync(false, Ct);
        string? resumed = await store.GetPublishingPauseAsync(Ct);
        await store.SetPublishingPausedAsync(true, Ct);
        string? second = await store.GetPublishingPauseAsync(Ct);

        // Assert
        (fresh, resumed).ShouldBe((null, null));
        first.ShouldNotBeNullOrEmpty();
        pausedAgain.ShouldBe(first, "pausing while paused is the same pause");
        second.ShouldNotBeNullOrEmpty();
        second.ShouldNotBe(first);
    }

    [Fact]
    public async Task GivenARebuildLease_WhenTwoExecutionsAskForItRenewItLetItExpireAndReleaseIt_ThenOnlyOneHoldsItAtATime()
    {
        // Arrange
        MaintenanceStores stores = await OwnStorageAsync();
        IMaintenanceStore store = stores.Maintenance;
        TimeSpan lease = TimeSpan.FromMinutes(10);
        DateTimeOffset now = Samples.Now;

        // Act
        bool first = await store.TryHoldRebuildLeaseAsync("a", now, lease, Ct);
        bool secondWhileHeld = await store.TryHoldRebuildLeaseAsync("b", now.AddMinutes(1), lease, Ct);
        bool renewed = await store.TryHoldRebuildLeaseAsync("a", now.AddMinutes(9), lease, Ct);
        bool secondBeforeRenewedExpiry = await store.TryHoldRebuildLeaseAsync("b", now.AddMinutes(12), lease, Ct);
        await store.ReleaseRebuildLeaseAsync("b", Ct);
        bool stillHeldAfterOthersRelease = !await store.TryHoldRebuildLeaseAsync("c", now.AddMinutes(13), lease, Ct);
        bool secondAfterExpiry = await store.TryHoldRebuildLeaseAsync("b", now.AddMinutes(20), lease, Ct);
        bool firstAfterLosingIt = await store.TryHoldRebuildLeaseAsync("a", now.AddMinutes(21), lease, Ct);
        await store.ReleaseRebuildLeaseAsync("b", Ct);
        bool firstAfterRelease = await store.TryHoldRebuildLeaseAsync("a", now.AddMinutes(22), lease, Ct);

        // Assert
        first.ShouldBeTrue();
        secondWhileHeld.ShouldBeFalse("a live lease of another execution refuses");
        renewed.ShouldBeTrue("the holder renews it");
        secondBeforeRenewedExpiry.ShouldBeFalse("the renewal moved the expiry");
        stillHeldAfterOthersRelease.ShouldBeTrue("only the holder releases it");
        secondAfterExpiry.ShouldBeTrue("an expired lease can be taken");
        firstAfterLosingIt.ShouldBeFalse("the former holder lost it");
        firstAfterRelease.ShouldBeTrue("a released lease is free");
        (await store.IsPublishingPausedAsync(Ct)).ShouldBeFalse("the lease is not the pause");
    }

    [Fact]
    public async Task GivenAggregatesOfEveryKind_WhenClearedPageByPageUntilNoTokenIsLeft_ThenEveryAggregateIsGoneAndThePauseIsKept()
    {
        // Arrange: track records on an agent and an instrument, a direction entry and counted evidence, over more
        // rows than one call clears.
        MaintenanceStores stores = await OwnStorageAsync();
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        QxId learning = Samples.NewId();
        ClaimContribution contribution = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        for (int i = 0; i < 3; i++)
        {
            VersionRef thesis = new(Samples.NewId(), 1);
            QxId claim = Samples.NewId();
            await stores.TrackRecords.ApplyToAgentAsync(agent, thesis, claim, contribution, Ct);
            await stores.TrackRecords.ApplyToInstrumentAsync(Ko, agent, thesis, claim, contribution, false, 1, Ct);
        }

        await stores.Directions.ApplyAsync(new DirectionEntry(Ko, Samples.NewId(), 1, owner, MarketSide.Bull, Samples.Now.AddDays(30), false, false, 1), Ct);
        await stores.LearningEvidence.ApplyAsync(new EvidenceDecision(learning, "CTX", Samples.NewId(), EdgeType.DerivedFrom, owner, Ko, 8_105, Samples.Now, true, 1), Ct);
        await stores.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        List<int> deleted = [];
        string? token = null;
        for (int call = 0; call < 200; call++)
        {
            AggregateClearing page = await stores.Maintenance.ClearAggregatesAsync(3, token, Ct);
            deleted.Add(page.Deleted);
            token = page.ContinuationToken;
            if (token is null)
            {
                break;
            }
        }

        // Assert
        token.ShouldBeNull("clearing ends with a page that has no token");
        deleted.ShouldAllBe(d => d <= 3, "a page holds at most the rows asked for");
        deleted.Count.ShouldBeGreaterThan(1, "more rows than one page were cleared, following the token");
        deleted.Sum().ShouldBeGreaterThanOrEqualTo(4);
        (await stores.TrackRecords.GetAgentAsync(agent, Ct)).ShouldBe(ResolutionTally.Empty);
        (await stores.TrackRecords.GetInstrumentAsync(Ko, Ct)).ShouldBe(ResolutionTally.Empty);
        (await stores.Directions.GetOwnerAsync(Ko, owner, Ct)).ShouldBe(OwnerDirections.None);
        (await stores.LearningEvidence.GetTallyAsync(learning, "CTX", DateTimeOffset.MaxValue, Ct)).ShouldBeNull();
        (await stores.Maintenance.IsPublishingPausedAsync(Ct)).ShouldBeTrue("the pause is not an aggregate");

        // A contribution applied again after the clear counts once: no contribution row was left behind.
        await stores.TrackRecords.ApplyToAgentAsync(agent, new VersionRef(Samples.NewId(), 1), Samples.NewId(), contribution, Ct);
        (await stores.TrackRecords.GetAgentAsync(agent, Ct)).Decided.ShouldBe(1);
    }
}

/// <summary>The stores a <see cref="MaintenanceStoreContract"/> test uses, over storage of its own.</summary>
public sealed record MaintenanceStores(IMaintenanceStore Maintenance, ITrackRecordStore TrackRecords, IDirectionStore Directions, ILearningEvidenceStore LearningEvidence);
