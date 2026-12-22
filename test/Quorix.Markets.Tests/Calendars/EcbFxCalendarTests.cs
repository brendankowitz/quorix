// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets.Tests.Calendars;

public sealed class EcbFxCalendarTests
{
    private static readonly SessionCalendar Calendar = EcbFxCalendar.Create();

    [Theory]
    [InlineData(2026, 1, 2, 13)]
    [InlineData(2026, 7, 1, 12)]
    public void GivenAWeekday_WhenItsSessionCloses_ThenItIsTheFixingAt1410InFrankfurt(int year, int month, int day, int utcHour)
    {
        Calendar.SessionClose(new DateOnly(year, month, day)).ShouldBe(new DateTimeOffset(year, month, day, utcHour, 10, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(2026, 1, 1)]
    [InlineData(2026, 4, 3)]
    [InlineData(2026, 4, 6)]
    [InlineData(2026, 5, 1)]
    [InlineData(2026, 12, 25)]
    [InlineData(2027, 3, 26)]
    [InlineData(2028, 4, 17)]
    [InlineData(2026, 1, 3)]
    public void GivenATargetClosingDayOrAWeekend_WhenAsked_ThenThereIsNoFixing(int year, int month, int day)
    {
        Calendar.IsSessionDay(new DateOnly(year, month, day)).ShouldBeFalse();
    }

    [Fact]
    public void GivenADateOutsideTheTranscribedYears_WhenAsked_ThenTheCalendarRefusesRatherThanGuesses()
    {
        Should.Throw<InvalidOperationException>(() => Calendar.IsSessionDay(new DateOnly(2029, 1, 2)));
        Should.Throw<InvalidOperationException>(() => Calendar.IsSessionDay(new DateOnly(2025, 12, 31)));
    }

    [Fact]
    public void GivenTheEcbMarket_WhenAClaimDateIsMapped_ThenItIsTheLastFixingOnOrBeforeItAndThereIsNoBenchmark()
    {
        // Arrange
        EcbFxResolver resolver = new(priceSource: null);
        InstrumentRef eurUsd = InstrumentRef.Create("ECB", "EUR-USD");

        // Act / Assert: 25 and 26 December 2026 are closing days, so the 26th maps to the 24th's fixing.
        resolver.DeadlineFor(new DateOnly(2026, 12, 26)).ShouldBe(new DateTimeOffset(2026, 12, 24, 13, 10, 0, TimeSpan.Zero));
        resolver.SupportsMetric(eurUsd, ClaimMetrics.Price).ShouldBeTrue();
        resolver.SupportsMetric(eurUsd, ClaimMetrics.ExcessReturn).ShouldBeFalse();
        resolver.OfficialSourceFor(eurUsd, ClaimMetrics.Price).ShouldBeNull("no source is wired");
    }
}
