// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using Quorix.Api.Endpoints;

namespace Quorix.Api.Tests;

public sealed class MarketMapCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenABuildStillRunningPastTheLifetime_WhenMoreRequestsArrive_ThenTheyJoinItAndTheLifetimeCountsFromItsCompletion()
    {
        // Arrange: a build that runs until released, longer than the lifetime.
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        MarketMapCache cache = new(clock);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int builds = 0;
        IResult view = Results.Ok();
        async Task<IResult> Build(CancellationToken token)
        {
            Interlocked.Increment(ref builds);
            await release.Task.WaitAsync(token);
            return view;
        }

        // Act
        Task<IResult> first = cache.GetAsync("all", Build, _ => true, Ct);
        clock.Advance(MarketMapCache.Lifetime * 2);
        Task<IResult> second = cache.GetAsync("all", Build, _ => true, Ct);
        clock.Advance(MarketMapCache.Lifetime * 2);
        Task<IResult> third = cache.GetAsync("all", Build, _ => true, Ct);
        release.SetResult();
        await Task.WhenAll(first, second, third);
        clock.Advance(MarketMapCache.Lifetime - TimeSpan.FromTicks(1));
        await cache.GetAsync("all", Build, _ => true, Ct);
        int beforeExpiry = builds;
        clock.Advance(TimeSpan.FromTicks(1));
        await cache.GetAsync("all", Build, _ => true, Ct);

        // Assert
        beforeExpiry.ShouldBe(1);
        builds.ShouldBe(2);
    }
}
