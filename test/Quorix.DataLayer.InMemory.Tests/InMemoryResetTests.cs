// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory.Stores;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Tests;

public sealed class InMemoryResetTests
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
}
