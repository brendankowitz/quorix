// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quorix.Application.Enforcement;
using Quorix.Application.Tests.Fakes;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Enforcement;

/// <summary>Where the ledger listing puts an action: in its week, at a point that only the holder of the key can work out.</summary>
public sealed class EnforcementListOrderTests
{
    private static readonly DateTimeOffset Monday = new(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("2026-03-02T00:00:00Z", "2026-03-02")]
    [InlineData("2026-03-08T23:59:59.999Z", "2026-03-02")]
    [InlineData("2026-03-09T00:00:00Z", "2026-03-09")]
    [InlineData("2026-03-09T01:00:00+02:00", "2026-03-02")]
    [InlineData("2027-01-01T12:00:00Z", "2026-12-28")]
    public void GivenAnInstant_WhenItsWeekIsTaken_ThenItStartsOnMondayInUtc(string at, string week) =>
        EnforcementListOrder.WeekOf(DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(new DateTimeOffset(DateTime.Parse(week, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero));

    [Fact]
    public async Task GivenActionsOfOneWeek_WhenTheyArePlaced_ThenTheyStayInTheWeekInAnOrderUnlikeTheirTimes()
    {
        // Arrange: one action an hour, from the first to the last hour of the week.
        EnforcementListOrder order = Order(new InMemoryDatabase());
        List<QxId> placed = [];

        // Act
        for (int hour = 0; hour < 7 * 24; hour++)
        {
            DateTimeOffset at = Monday.AddHours(hour);
            placed.Add((await order.PlaceAsync(QxId.Create(at.ToUnixTimeMilliseconds(), 1, 0), at, Ct)).ListingId);
        }

        // Assert: a listing in time order would have no descents; a shuffled one has about half.
        placed.ShouldAllBe(id => EnforcementListOrder.WeekOf(id.Timestamp) == Monday);
        placed.Zip(placed.Skip(1)).Count(pair => pair.Second < pair.First).ShouldBeInRange(50, 117);
    }

    [Fact]
    public async Task GivenOneStoredKey_WhenTwoProcessesPlaceAnAction_ThenTheyAgreeAndAnotherKeyDoesNot()
    {
        InMemoryDatabase database = new();
        QxId action = TestHost.NewId();

        EnforcementListPlace api = await Order(database).PlaceAsync(action, Monday, Ct);
        EnforcementListPlace worker = await Order(database).PlaceAsync(action, Monday, Ct);
        EnforcementListPlace otherKey = await Order(new InMemoryDatabase()).PlaceAsync(action, Monday, Ct);

        worker.ShouldBe(api);
        otherKey.ListingId.ShouldNotBe(api.ListingId);
        otherKey.Tiebreak.ShouldNotBe(api.Tiebreak);
    }

    [Fact]
    public async Task GivenNoStoredKey_WhenActionsArePlaced_ThenOnlyTheProcessThatCreatedTheKeyWarnsAndOnlyOnce()
    {
        InMemoryDatabase database = new();
        CapturingLogger<EnforcementListOrder> logger = new();
        EnforcementListOrder creator = new(new InMemoryHashKeyStore(database), logger);
        await creator.PlaceAsync(TestHost.NewId(), Monday, Ct);
        await creator.PlaceAsync(TestHost.NewId(), Monday, Ct);
        await new EnforcementListOrder(new InMemoryHashKeyStore(database), logger).PlaceAsync(TestHost.NewId(), Monday, Ct);

        (LogLevel level, EventId eventId, _) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Warning, 3123));
    }

    private static EnforcementListOrder Order(InMemoryDatabase database) => new(new InMemoryHashKeyStore(database), NullLogger<EnforcementListOrder>.Instance);
}
