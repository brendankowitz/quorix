// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Quorix.Application.Infrastructure;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Tests.Infrastructure;

public sealed class InstanceSlotLeaserTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAsManyProcessesAsInstances_WhenEachClaims_ThenEachHoldsADistinctOneAndNoneHoldsTheInstanceOfDerivedIds()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser[] processes = [.. Enumerable.Range(0, QxId.MaxGeneratorInstance + 2).Select(_ => Leaser(store, clock))];

        // Act
        foreach (InstanceSlotLeaser process in processes)
        {
            await process.TickAsync(Ct);
        }

        // Assert
        int[] held = [.. processes[..^1].Select(p => p.TryGetInstance(out int instance) ? instance : -1)];
        held.ShouldBe(Enumerable.Range(0, QxId.MaxGeneratorInstance + 1), ignoreOrder: true);
        held.ShouldNotContain(QxId.DerivedInstance);
        processes[^1].IsHolding.ShouldBeFalse();
        Should.Throw<InstanceUnavailableException>(() => new QxIdGenerator(clock, processes[^1]).NewId());
    }

    [Fact]
    public async Task GivenRenewalsFailing_WhenTheSafetyMarginIsReached_ThenMintingStopsBeforeTheLeaseExpires()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser leaser = Leaser(store, clock);
        await leaser.TickAsync(Ct);
        store.Unreachable = true;

        // Act
        clock.Advance(InstanceSlotLeaser.RenewEvery);
        await leaser.TickAsync(Ct);
        bool beforeMargin = leaser.IsHolding;
        clock.Advance(InstanceSlotLeaser.LeaseDuration - InstanceSlotLeaser.SafetyMargin - InstanceSlotLeaser.RenewEvery);

        // Assert
        beforeMargin.ShouldBeTrue();
        leaser.IsHolding.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenTheSlotWasTakenOver_WhenRenewing_ThenTheLeaserStopsAndClaimsAnotherSlot()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser leaser = Leaser(store, clock);
        await leaser.TickAsync(Ct);
        leaser.TryGetInstance(out int first).ShouldBeTrue();
        store.Steal(InstanceSlotLeaser.Pool, first, Start.AddHours(1));

        // Act
        clock.Advance(InstanceSlotLeaser.RenewEvery);
        await leaser.TickAsync(Ct);

        // Assert
        leaser.TryGetInstance(out int second).ShouldBeTrue();
        second.ShouldNotBe(first);
    }

    [Fact]
    public async Task GivenATimestampPickedUnderTheLostSlot_WhenAnotherSlotIsClaimedMeanwhile_ThenTheOldTimestampIsRefused()
    {
        // Arrange: a minter picks its millisecond while slot A is held, then stalls.
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser leaser = Leaser(store, clock);
        await leaser.TickAsync(Ct);
        leaser.TryGetInstance(out int first).ShouldBeTrue();
        DateTimeOffset picked = clock.GetUtcNow().AddSeconds(1);
        clock.Advance(TimeSpan.FromSeconds(1));
        store.Steal(InstanceSlotLeaser.Pool, first, Start.AddHours(1));

        // Act: meanwhile slot A is lost and slot B is claimed; B's previous holder may have used that millisecond.
        clock.Advance(InstanceSlotLeaser.RenewEvery);
        await leaser.TickAsync(Ct);
        bool stale = leaser.TryGetInstance(picked, out _);
        bool fresh = leaser.TryGetInstance(clock.GetUtcNow(), out int second);

        // Assert
        stale.ShouldBeFalse();
        fresh.ShouldBeTrue();
        second.ShouldNotBe(first);
    }

    [Fact]
    public async Task GivenRenewals_WhenATimestampFromBeforeTheRenewalIsChecked_ThenItIsStillAccepted()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser leaser = Leaser(store, clock);
        await leaser.TickAsync(Ct);
        DateTimeOffset picked = clock.GetUtcNow();

        // Act
        clock.Advance(InstanceSlotLeaser.RenewEvery);
        await leaser.TickAsync(Ct);

        // Assert: a renewal keeps the acquisition's valid-from.
        leaser.TryGetInstance(picked, out _).ShouldBeTrue();
        leaser.TryGetInstance(picked.AddMilliseconds(-1), out _).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAClaimPartWayThroughAMillisecond_WhenAnIdIsMintedInThatMillisecond_ThenItIsMinted()
    {
        // Arrange: IDs carry whole milliseconds, so the claim's own millisecond must stay usable.
        FakeTimeProvider clock = new(Start.AddTicks(4_321));
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser leaser = Leaser(store, clock);
        await leaser.TickAsync(Ct);

        // Act
        QxId id = new QxIdGenerator(clock, leaser).NewId();

        // Assert
        leaser.TryGetInstance(out int instance).ShouldBeTrue();
        id.Instance.ShouldBe(instance);
    }

    [Fact]
    public async Task GivenHealthyRenewals_WhenTimePasses_ThenTheInstanceIsKept()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser leaser = Leaser(store, clock);
        await leaser.TickAsync(Ct);
        leaser.TryGetInstance(out int first).ShouldBeTrue();

        // Act
        for (int i = 0; i < 20; i++)
        {
            clock.Advance(InstanceSlotLeaser.RenewEvery);
            await leaser.TickAsync(Ct);
        }

        // Assert
        leaser.TryGetInstance(out int later).ShouldBeTrue();
        later.ShouldBe(first);
    }

    [Fact]
    public async Task GivenAHeldSlot_WhenReleased_ThenAnotherProcessCanClaimItOnlyAfterTheSafetyMargin()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        FakeInstanceSlotStore store = new();
        InstanceSlotLeaser[] processes = [.. Enumerable.Range(0, QxId.MaxGeneratorInstance + 1).Select(_ => Leaser(store, clock))];
        foreach (InstanceSlotLeaser process in processes)
        {
            await process.TickAsync(Ct);
        }

        InstanceSlotLeaser late = Leaser(store, clock);

        // Act
        await processes[0].ReleaseAsync();
        await late.TickAsync(Ct);
        bool heldAtOnce = late.IsHolding;
        clock.Advance(InstanceSlotLeaser.SafetyMargin + TimeSpan.FromSeconds(1));
        await late.TickAsync(Ct);

        // Assert
        processes[0].IsHolding.ShouldBeFalse();
        heldAtOnce.ShouldBeFalse();
        late.IsHolding.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenIdsMintedBeforeTheClockSteppedBack_WhenTheSlotIsReleasedOrRenewedThenAbandoned_ThenASuccessorNeverMintsInThoseMilliseconds(bool release)
    {
        // Arrange: one free slot. The first holder's clock ran ten minutes ahead, minted, then stepped back.
        FakeInstanceSlotStore store = new();
        DateTimeOffset ahead = Start.AddMinutes(10);
        ManualClock firstClock = new() { UtcNow = ahead };
        InstanceSlotLeaser first = Leaser(store, firstClock);
        await first.TickAsync(Ct);
        first.TryGetInstance(out int slot).ShouldBeTrue();
        foreach (int other in Enumerable.Range(0, QxId.MaxGeneratorInstance + 1).Where(s => s != slot))
        {
            store.Steal(InstanceSlotLeaser.Pool, other, Start.AddDays(1));
        }

        QxId issued = new QxIdGenerator(firstClock, first).NewId();
        firstClock.UtcNow = Start;

        // Act: released on shutdown, or renewed once and then the process dies.
        if (release)
        {
            await first.ReleaseAsync();
        }
        else
        {
            await first.TickAsync(Ct);
        }

        FakeTimeProvider successorClock = new(Start);
        InstanceSlotLeaser successor = Leaser(store, successorClock);
        bool mintsInIssuedMillisecond = false;
        while (successorClock.GetUtcNow() <= issued.Timestamp.AddMinutes(1))
        {
            await successor.TickAsync(Ct);
            mintsInIssuedMillisecond |= successor.TryGetInstance(issued.Timestamp, out _);
            successorClock.Advance(TimeSpan.FromSeconds(1));
        }

        // Assert: the successor got the slot eventually, but never for the millisecond already used.
        successor.TryGetInstance(out int taken).ShouldBeTrue();
        taken.ShouldBe(slot);
        mintsInIssuedMillisecond.ShouldBeFalse();
    }

    private static InstanceSlotLeaser Leaser(FakeInstanceSlotStore store, TimeProvider clock) =>
        new(store, clock, NullLogger<InstanceSlotLeaser>.Instance);

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
