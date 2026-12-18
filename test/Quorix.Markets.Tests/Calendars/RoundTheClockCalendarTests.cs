// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;

namespace Quorix.Markets.Tests.Calendars;

public sealed class RoundTheClockCalendarTests
{
    private static readonly SessionCalendar Calendar = SessionCalendar.RoundTheClock();

    [Fact]
    public void GivenAnyInstant_WhenTheNextAndPreviousClosesAreAsked_ThenTheyAreMidnightUtcMarksAroundIt()
    {
        Gen.Long[0, Fixtures.Utc(2100, 1, 1).ToUnixTimeMilliseconds()].Select(DateTimeOffset.FromUnixTimeMilliseconds).Sample(instant =>
        {
            DateTimeOffset next = Calendar.NextClose(instant);
            DateTimeOffset previous = Calendar.PreviousClose(instant);
            return next > instant && previous <= instant && next.TimeOfDay == TimeSpan.Zero && previous.TimeOfDay == TimeSpan.Zero
                && next - previous <= TimeSpan.FromDays(1) + TimeSpan.FromMilliseconds(1);
        });
    }

    [Fact]
    public void GivenASaturday_WhenItsMarkIsAsked_ThenItIsThatDaysMidnightUtc()
    {
        Calendar.IsSessionDay(new DateOnly(2026, 12, 19)).ShouldBeTrue();
        Calendar.SessionClose(new DateOnly(2026, 12, 19)).ShouldBe(Fixtures.Utc(2026, 12, 19));
    }
}
