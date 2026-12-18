// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// The NYSE and Nasdaq session calendar for 2026 to 2028: weekdays, minus the holidays below, closing
/// at 16:00 America/New_York (13:00 on early-close days).
/// </summary>
/// <remarks>
/// <para>
/// <b>Source and maintenance.</b> The dates come from the NYSE holiday and early-close schedule
/// (nyse.com/markets/hours-calendars); Nasdaq follows the same days. Verified against
/// nyse.com/markets/hours-calendars on 2026-12-18. They are transcribed data, not computed, so they must be
/// extended and re-checked every year. Outside 2026 to 2028 the calendar throws instead of guessing.
/// </para>
/// <para>Time zone id <c>America/New_York</c> resolves on Linux and Windows with invariant globalization.</para>
/// </remarks>
public static class UsEquityCalendar
{
    /// <summary>The IANA zone of the exchanges.</summary>
    public const string TimeZoneId = "America/New_York";

    /// <summary>The regular close, local time.</summary>
    public static readonly TimeOnly RegularClose = new(16, 0);

    /// <summary>The early close, local time (day before Independence Day, day after Thanksgiving).</summary>
    public static readonly TimeOnly EarlyClose = new(13, 0);

    private static readonly DateOnly[] FullDayHolidays =
    [
        // 2026
        new(2026, 1, 1),   // New Year's Day
        new(2026, 1, 19),  // Martin Luther King Jr. Day
        new(2026, 2, 16),  // Washington's Birthday
        new(2026, 4, 3),   // Good Friday
        new(2026, 5, 25),  // Memorial Day
        new(2026, 6, 19),  // Juneteenth
        new(2026, 7, 3),   // Independence Day (observed; July 4 is a Saturday)
        new(2026, 9, 7),   // Labor Day
        new(2026, 11, 26), // Thanksgiving Day
        new(2026, 12, 25), // Christmas Day
        // 2027
        new(2027, 1, 1),   // New Year's Day
        new(2027, 1, 18),  // Martin Luther King Jr. Day
        new(2027, 2, 15),  // Washington's Birthday
        new(2027, 3, 26),  // Good Friday
        new(2027, 5, 31),  // Memorial Day
        new(2027, 6, 18),  // Juneteenth (observed; June 19 is a Saturday)
        new(2027, 7, 5),   // Independence Day (observed; July 4 is a Sunday)
        new(2027, 9, 6),   // Labor Day
        new(2027, 11, 25), // Thanksgiving Day
        new(2027, 12, 24), // Christmas Day (observed; December 25 is a Saturday)
        // 2028 (New Year's Day falls on a Saturday: no weekday closure on 2027-12-31)
        new(2028, 1, 17),  // Martin Luther King Jr. Day
        new(2028, 2, 21),  // Washington's Birthday
        new(2028, 4, 14),  // Good Friday
        new(2028, 5, 29),  // Memorial Day
        new(2028, 6, 19),  // Juneteenth
        new(2028, 7, 4),   // Independence Day
        new(2028, 9, 4),   // Labor Day
        new(2028, 11, 23), // Thanksgiving Day
        new(2028, 12, 25), // Christmas Day
    ];

    private static readonly DateOnly[] EarlyCloseDays =
    [
        new(2026, 11, 27), // day after Thanksgiving
        new(2026, 12, 24), // Christmas Eve
        new(2027, 11, 26), // day after Thanksgiving
        new(2028, 7, 3),   // day before Independence Day
        new(2028, 11, 24), // day after Thanksgiving
    ];

    /// <summary>The first date covered.</summary>
    public static readonly DateOnly CoverageFrom = new(2026, 1, 1);

    /// <summary>The last date covered.</summary>
    public static readonly DateOnly CoverageTo = new(2028, 12, 31);

    /// <summary>The full-day holidays, as data.</summary>
    public static IReadOnlyList<DateOnly> Holidays => FullDayHolidays;

    /// <summary>Builds the calendar.</summary>
    public static SessionCalendar Create() =>
        new(
            TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId),
            RegularClose,
            tradesWeekends: false,
            FullDayHolidays,
            EarlyCloseDays.ToDictionary(d => d, _ => EarlyClose),
            CoverageFrom,
            CoverageTo);
}
