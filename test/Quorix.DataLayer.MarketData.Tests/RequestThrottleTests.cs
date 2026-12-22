// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Time.Testing;

namespace Quorix.DataLayer.MarketData.Tests;

public sealed class RequestThrottleTests
{
    [Fact]
    public async Task GivenARateOfTwoASecond_WhenThreeRequestsArriveAtOnce_ThenTheyAreSpacedHalfASecondApart()
    {
        // Arrange
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero));
        RequestThrottle throttle = new(2, time);

        // Act
        Task first = throttle.WaitAsync(CancellationToken.None);
        Task second = throttle.WaitAsync(CancellationToken.None);
        Task third = throttle.WaitAsync(CancellationToken.None);

        // Assert
        first.IsCompleted.ShouldBeTrue();
        second.IsCompleted.ShouldBeFalse();
        time.Advance(TimeSpan.FromMilliseconds(500));
        await second;
        third.IsCompleted.ShouldBeFalse();
        time.Advance(TimeSpan.FromMilliseconds(500));
        await third;
    }

    [Fact]
    public void GivenARateBelowOne_WhenBuilt_ThenItIsRefused()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new RequestThrottle(0, TimeProvider.System));
    }
}
