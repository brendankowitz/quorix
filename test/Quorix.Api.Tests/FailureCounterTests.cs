// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Time.Testing;
using Quorix.Api.Abuse;

namespace Quorix.Api.Tests;

public sealed class FailureCounterTests
{
    private const int Capacity = 100;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    [Fact]
    public void GivenACounterFullOfLiveKeys_WhenManyNewKeysArriveWithinASecond_ThenItIsScannedOnceAndTheyAreNotTracked()
    {
        // Arrange: threshold 1, so a tracked key trips on its first failure and an untracked one never does.
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        FailureCounter counter = new(threshold: 1, Window, duration: TimeSpan.FromSeconds(1), clock, maxEntries: Capacity);
        for (int i = 0; i < Capacity; i++)
        {
            counter.Record("live-" + i).ShouldBeTrue();
        }

        // Act
        int trackedWhileFull = Enumerable.Range(0, 1000).Count(i => counter.Record("new-" + i));
        clock.Advance(TimeSpan.FromMilliseconds(999));
        bool trackedLaterInTheSameSecond = counter.Record("late");

        // Assert
        counter.FullScans.ShouldBe(1);
        trackedWhileFull.ShouldBe(0);
        trackedLaterInTheSameSecond.ShouldBeFalse();
    }

    [Fact]
    public void GivenAFullCounterWhoseKeysWentIdle_WhenANewKeyArrivesAfterTheInterval_ThenItIsPrunedAndTheKeyTracked()
    {
        // Arrange
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        FailureCounter counter = new(threshold: 1, Window, duration: TimeSpan.FromSeconds(1), clock, maxEntries: Capacity);
        for (int i = 0; i < Capacity; i++)
        {
            counter.Record("live-" + i);
        }

        counter.Record("refused").ShouldBeFalse();

        // Act
        clock.Advance(Window + FailureCounter.FullPruneInterval);
        bool tracked = counter.Record("after-idle");

        // Assert
        tracked.ShouldBeTrue();
        counter.FullScans.ShouldBe(2);
    }
}
