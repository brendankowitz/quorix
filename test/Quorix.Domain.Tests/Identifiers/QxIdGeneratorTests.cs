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
        QxIdGenerator generator = new(clock, new QxIdGeneratorOptions { InstanceId = 3 });

        // Act
        QxId[] ids = [.. Enumerable.Range(0, 20_000).Select(_ => generator.NewId())];

        // Assert
        ids.Zip(ids.Skip(1)).ShouldAllBe(pair => pair.First < pair.Second);
        ids.ShouldAllBe(id => id.Instance == 3);
    }

    [Fact]
    public void GivenTwoInstancesOnTheSameFrozenClock_WhenBothCreateIds_ThenTheyNeverCollide()
    {
        // Arrange
        FakeTimeProvider clock = new(Start);
        QxIdGenerator first = new(clock, new QxIdGeneratorOptions { InstanceId = 0 });
        QxIdGenerator second = new(clock, new QxIdGeneratorOptions { InstanceId = 1 });

        // Act
        QxId[] ids = [.. Enumerable.Range(0, 10_000).SelectMany(_ => new[] { first.NewId(), second.NewId() })];

        // Assert
        ids.Distinct().Count().ShouldBe(ids.Length);
    }

    [Fact]
    public void GivenAnInstanceIdOutsideAGeneratorsRange_WhenConfigured_ThenItIsRejected()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new QxIdGeneratorOptions { InstanceId = 16 });
        Should.Throw<ArgumentOutOfRangeException>(() => new QxIdGeneratorOptions { InstanceId = QxId.DerivedInstance });
        Should.Throw<ArgumentOutOfRangeException>(() => new QxIdGeneratorOptions { InstanceId = -1 });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(QxId.DerivedInstance)]
    [InlineData(16)]
    public void GivenASourceThatGivesAnInstanceNoGeneratorMayHave_WhenAnIdIsCreated_ThenItIsRefused(int instance)
    {
        QxIdGenerator generator = new(new FakeTimeProvider(Start), new Source(instance));

        Should.Throw<InvalidOperationException>(() => generator.NewId());
    }

    [Fact]
    public void GivenAClockThatMovesBackwards_WhenIdsAreCreated_ThenTheyStillIncrease()
    {
        // Arrange
        ManualClock clock = new() { UtcNow = Start };
        QxIdGenerator generator = new(clock, new QxIdGeneratorOptions());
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
        QxIdGenerator generator = new(clock, new QxIdGeneratorOptions());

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
        QxIdGenerator generator = new(new FakeTimeProvider(Start), new QxIdGeneratorOptions { InstanceId = QxId.MaxGeneratorInstance });
        ConcurrentBag<QxId[]> batches = [];

        // Act
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            batches.Add([.. Enumerable.Range(0, 5_000).Select(_ => generator.NewId())]), TestContext.Current.CancellationToken)));

        // Assert
        batches.SelectMany(b => b).Distinct().Count().ShouldBe(40_000);
        batches.ShouldAllBe(batch => batch.Zip(batch.Skip(1)).All(pair => pair.First < pair.Second));
    }

    /// <summary>A clock that can be set backwards, which FakeTimeProvider refuses.</summary>
    [Fact]
    public void GivenAProcessThatStallsAfterTheLeaseCheck_WhenItResumesPastTheExpiry_ThenItsIdKeepsAPreExpiryTimestampOrIsRefused()
    {
        // Arrange: the lease covers IDs stamped before Expiry; the process stalls for a minute right after
        // asking, long enough for another process to claim the slot.
        DateTimeOffset expiry = Start.AddSeconds(1);
        ManualClock clock = new() { UtcNow = expiry.AddMilliseconds(-1) };
        StallingLease lease = new(clock, expiry, TimeSpan.FromMinutes(1));
        QxIdGenerator generator = new(clock, lease);

        // Act
        QxId? id = null;
        try
        {
            id = generator.NewId();
        }
        catch (InstanceUnavailableException)
        {
        }

        // Assert
        lease.Asked.ShouldBeTrue();
        if (id is { } minted)
        {
            minted.Timestamp.ShouldBeLessThan(expiry);
        }
    }

    [Fact]
    public void GivenALeaseThatEndsWithinABorrowedMillisecond_WhenTheSequenceRunsOut_ThenTheBorrowedIdIsRefused()
    {
        // Arrange: a frozen clock one millisecond before the lease ends, so exhausting the sequence would
        // borrow the first millisecond outside it.
        DateTimeOffset expiry = Start.AddMilliseconds(1);
        ManualClock clock = new() { UtcNow = Start };
        QxIdGenerator generator = new(clock, new StallingLease(clock, expiry, TimeSpan.Zero));

        // Act
        List<QxId> ids = [];
        Exception? refused = null;
        try
        {
            for (int i = 0; i <= QxId.MaxSequence + 1; i++)
            {
                ids.Add(generator.NewId());
            }
        }
        catch (InstanceUnavailableException exception)
        {
            refused = exception;
        }

        // Assert
        refused.ShouldNotBeNull();
        ids.ShouldAllBe(id => id.Timestamp < expiry);
    }

    /// <summary>A lease valid for IDs stamped before <c>expiry</c>; the clock jumps by <c>stall</c> each time it is asked.</summary>
    private sealed class Source(int instance) : IInstanceIdSource
    {
        public bool TryGetInstance(DateTimeOffset at, out int value)
        {
            value = instance;
            return true;
        }
    }

    private sealed class StallingLease(ManualClock clock, DateTimeOffset expiry, TimeSpan stall) : IInstanceIdSource
    {
        public bool Asked { get; private set; }

        public bool TryGetInstance(DateTimeOffset at, out int instance)
        {
            Asked = true;
            bool held = at < expiry;
            clock.UtcNow += stall;
            instance = held ? 5 : -1;
            return held;
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
