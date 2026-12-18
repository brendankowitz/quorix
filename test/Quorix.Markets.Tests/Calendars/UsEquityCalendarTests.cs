// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;

namespace Quorix.Markets.Tests.Calendars;

public sealed class UsEquityCalendarTests
{
    private static readonly SessionCalendar Calendar = UsEquityCalendar.Create();

    // 2026-01-06 to 2028-12-20, in Unix milliseconds: well inside coverage so a close is always found.
    private static readonly Gen<DateTimeOffset> Instant =
        Gen.Long[Fixtures.Utc(2026, 1, 6).ToUnixTimeMilliseconds(), Fixtures.Utc(2028, 12, 20).ToUnixTimeMilliseconds()]
            .Select(DateTimeOffset.FromUnixTimeMilliseconds);

    [Fact]
    public void GivenAnyInstant_WhenTheNextCloseIsAsked_ThenItIsASessionCloseStrictlyAfterAndNothingCloserExists()
    {
        Instant.Sample(instant =>
        {
            // Act
            DateTimeOffset next = Calendar.NextClose(instant);

            // Assert
            DateOnly day = Calendar.LocalDate(next);
            bool isSessionClose = Calendar.IsSessionDay(day) && Calendar.SessionClose(day) == next;
            DateTimeOffset previousOfNext = Calendar.PreviousClose(next.AddTicks(-1));
            return isSessionClose && next > instant && previousOfNext <= instant;
        });
    }

    [Fact]
    public void GivenAnyInstant_WhenThePreviousCloseIsAsked_ThenItIsASessionCloseAtOrBeforeAndNothingCloserExists()
    {
        Instant.Sample(instant =>
        {
            // Act
            DateTimeOffset previous = Calendar.PreviousClose(instant);

            // Assert
            DateOnly day = Calendar.LocalDate(previous);
            bool isSessionClose = Calendar.IsSessionDay(day) && Calendar.SessionClose(day) == previous;
            return isSessionClose && previous <= instant && Calendar.NextClose(previous) > instant;
        });
    }

    [Fact]
    public void GivenTheHolidayData_WhenInspected_ThenNoHolidayFallsOnAWeekendOrOutsideCoverage()
    {
        Calendar.Holidays.ShouldAllBe(h => h.DayOfWeek != DayOfWeek.Saturday && h.DayOfWeek != DayOfWeek.Sunday);
        Calendar.Holidays.ShouldAllBe(h => h >= UsEquityCalendar.CoverageFrom && h <= UsEquityCalendar.CoverageTo);
        Calendar.Holidays.Count.ShouldBe(10 + 10 + 9);
    }

    [Fact]
    public void GivenAnEstablishedTimeZoneId_WhenTheCalendarIsBuiltUnderInvariantGlobalization_ThenTheZoneResolves()
    {
        Calendar.TimeZone.Id.ShouldBe("America/New_York");
    }

    [Theory]
    [InlineData(2026, 3, 6, 21)]  // Friday before the spring-forward change: 16:00 EST is 21:00 UTC.
    [InlineData(2026, 3, 9, 20)]  // Monday after it: 16:00 EDT is 20:00 UTC.
    [InlineData(2026, 10, 30, 20)] // Friday before the fall-back change: EDT.
    [InlineData(2026, 11, 2, 21)] // Monday after it: EST.
    public void GivenSessionsAroundADaylightSavingChange_WhenTheCloseIsAsked_ThenItIs1600NewYorkTime(int year, int month, int day, int utcHour)
    {
        Calendar.SessionClose(new DateOnly(year, month, day)).ShouldBe(Fixtures.Utc(year, month, day, utcHour));
    }

    [Fact]
    public void GivenTheDayAfterThanksgiving_WhenTheCloseIsAsked_ThenItIsTheEarly1300Close()
    {
        Calendar.SessionClose(new DateOnly(2026, 11, 27)).ShouldBe(Fixtures.Utc(2026, 11, 27, 18));
    }

    [Fact]
    public void GivenAWeekendAfterAFriday_WhenTheNextCloseIsAsked_ThenItIsMondaysClose()
    {
        Calendar.NextClose(Fixtures.Utc(2026, 3, 6, 21)).ShouldBe(Fixtures.Utc(2026, 3, 9, 20));
    }

    [Fact]
    public void GivenAHolidayWeekend_WhenTheLastSessionOnOrBeforeIsAsked_ThenItSkipsTheHoliday()
    {
        // 2026-07-03 (Friday) is the observed Independence Day holiday.
        Calendar.LastSessionOnOrBefore(new DateOnly(2026, 7, 5)).ShouldBe(new DateOnly(2026, 7, 2));
        Calendar.IsHoliday(new DateOnly(2026, 7, 3)).ShouldBeTrue();
    }

    [Fact]
    public void GivenADateOutsideCoverage_WhenAskedAboutTheSession_ThenItFailsInsteadOfGuessing()
    {
        Should.Throw<InvalidOperationException>(() => Calendar.IsSessionDay(new DateOnly(2029, 1, 2)))
            .Message.ShouldContain("add the new year's holidays");
    }

    [Fact]
    public void GivenAHoliday_WhenItsCloseIsAsked_ThenItFailsWithAPlainMessage()
    {
        Should.Throw<ArgumentException>(() => Calendar.SessionClose(new DateOnly(2026, 12, 25)))
            .Message.ShouldContain("not a session day");
    }
}
