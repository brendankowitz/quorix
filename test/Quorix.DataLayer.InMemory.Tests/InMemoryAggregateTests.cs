// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory.Stores;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.InMemory.Tests;

public sealed class InMemoryAggregateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAResetWhoseClearStepRunsTwice_WhenRowsWereRecordedBetweenTheCalls_ThenOnlyTheFirstCallClearsAndMovesTheEpoch()
    {
        // Arrange: a reset cleared once; then a write records a row under the epoch the clear moved to.
        InMemoryDatabase db = new();
        InMemoryAggregateReadinessStore readiness = new(db);
        InMemoryDirectionStore directions = new(db);
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "KO");
        QxId owner = Samples.NewId();
        DirectionEntry entry = new(instrument, Samples.NewId(), 1, owner, MarketSide.Bull, Samples.Now.AddDays(30), false, false, 1);
        await directions.ApplyAsync(entry, Ct);
        await readiness.BeginResetAsync(Samples.Now, Ct);
        (await readiness.ClearAggregatesAsync(Ct)).ShouldBeTrue();
        long epoch = await readiness.GetEpochAsync(Ct);
        await directions.ApplyAsync(entry, Ct);

        // Act: an overlapping execution of the same step.
        bool again = await readiness.ClearAggregatesAsync(Ct);

        // Assert
        again.ShouldBeTrue();
        (await readiness.GetEpochAsync(Ct)).ShouldBe(epoch);
        (await directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct)).BullUntil.ShouldBe(entry.ExpiresAt, "a row recorded after the clear is kept");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenADamagedTally_WhenAnOverrideFailsToApply_ThenTheContributionIsUnchangedAndTheReplayAppliesItAfterTheRecount(bool onInstrument)
    {
        // Arrange: a claim's contribution applied, then the tallies lost while the contribution rows remain.
        InMemoryDatabase db = new();
        InMemoryTrackRecordStore store = new(db);
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "KO");
        QxId agent = Samples.NewId();
        VersionRef thesis = new(Samples.NewId(), 1);
        QxId claim = Samples.NewId();
        ClaimContribution first = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        ClaimContribution overriding = ClaimContribution.Full(Verdict.Rejected, new Probability(7_000));
        Task<bool> Apply(ClaimContribution contribution) => onInstrument
            ? store.ApplyToInstrumentAsync(instrument, agent, thesis, claim, contribution, false, 1, Ct)
            : store.ApplyToAgentAsync(agent, thesis, claim, contribution, Ct);
        await Apply(first);
        db.ClearTrackRecordTallies();

        // Act
        await Should.ThrowAsync<ArgumentException>(() => Apply(overriding));
        await store.RecountAgentAsync(agent, "pass-1", Ct);
        await store.RecountInstrumentAsync(instrument, "pass-1", Ct);
        bool replayed = await Apply(overriding);

        // Assert: the failed apply stored nothing, so the replay is not taken for a duplicate.
        replayed.ShouldBeTrue();
        ResolutionTally tally = onInstrument ? await store.GetInstrumentAsync(instrument, Ct) : await store.GetAgentAsync(agent, Ct);
        tally.ShouldBe(ResolutionTally.Of([overriding]));
    }
}
