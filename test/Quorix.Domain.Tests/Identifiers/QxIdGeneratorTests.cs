// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Tests.Identifiers;

public sealed class QxIdGeneratorTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void GivenAFrozenClock_WhenMoreIdsThanASequenceHoldsAreCreated_ThenEveryIdIsGreaterThanTheLast()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        QxIdGenerator generator = new(clock);

        // Act
        QxId[] ids = [.. Enumerable.Range(0, 70_000).Select(_ => generator.NewId())];

        // Assert
        ids.Zip(ids.Skip(1)).ShouldAllBe(pair => pair.First < pair.Second);
    }

    [Fact]
    public void GivenAClockThatMovesBackwards_WhenIdsAreCreated_ThenTheyStillIncrease()
    {
        // Arrange
        ManualClock clock = new() { UtcNow = Start };
        QxIdGenerator generator = new(clock);
        QxId before = generator.NewId();

        // Act
        clock.UtcNow = Start.AddMinutes(-5);
        QxId after = generator.NewId();

        // Assert
        after.ShouldBeGreaterThan(before);
    }

    [Fact]
    public void GivenTheClockAdvances_WhenAnIdIsCreated_ThenItCarriesTheNewTime()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        QxIdGenerator generator = new(clock);

        // Act
        clock.Advance(TimeSpan.FromSeconds(3));
        QxId id = generator.NewId();

        // Assert
        id.Timestamp.ShouldBe(Start.AddSeconds(3));
    }

    [Fact]
    public async Task GivenManyThreads_WhenIdsAreCreatedConcurrently_ThenAllAreDistinctAndIncreasingPerThread()
    {
        // Arrange
        QxIdGenerator generator = new(new FakeTimeProvider(Start));
        ConcurrentBag<QxId[]> batches = [];

        // Act
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            batches.Add([.. Enumerable.Range(0, 5_000).Select(_ => generator.NewId())]), TestContext.Current.CancellationToken)));

        // Assert
        batches.SelectMany(b => b).Distinct().Count().ShouldBe(40_000);
        batches.ShouldAllBe(batch => batch.Zip(batch.Skip(1)).All(pair => pair.First < pair.Second));
    }

    /// <summary>A clock that can be set backwards, which FakeTimeProvider refuses.</summary>
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
