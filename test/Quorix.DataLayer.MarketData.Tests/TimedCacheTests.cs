// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Time.Testing;

namespace Quorix.DataLayer.MarketData.Tests;

public sealed class TimedCacheTests
{
    [Fact]
    public async Task GivenALoadStillStarting_WhenASecondCallerAsksForTheSameKey_ThenOneLoadIsStartedAndShared()
    {
        // Arrange: the first load holds its caller until a second load starts, or a second has passed.
        TimedCache<string, int> cache = new(TimeSpan.FromHours(1), new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero)));
        using ManualResetEventSlim firstStarted = new();
        using ManualResetEventSlim secondStarted = new();
        int loads = 0;
        Task<int> Load()
        {
            int load = Interlocked.Increment(ref loads);
            if (load == 1)
            {
                firstStarted.Set();
                secondStarted.Wait(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
            }
            else
            {
                secondStarted.Set();
            }

            return Task.FromResult(load);
        }

        // Act
        Task<int> first = Task.Run(() => cache.GetAsync("map", Load), TestContext.Current.CancellationToken);
        firstStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken).ShouldBeTrue();
        Task<int> second = Task.Run(() => cache.GetAsync("map", Load), TestContext.Current.CancellationToken);
        int[] values = await Task.WhenAll(first, second);

        // Assert
        loads.ShouldBe(1);
        values.ShouldBe([1, 1]);
    }
}
