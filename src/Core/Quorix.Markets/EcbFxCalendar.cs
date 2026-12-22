// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// The days the ECB publishes its euro foreign exchange reference rates, 2026 to 2028: TARGET business days
/// (weekdays except the TARGET closing days below), each marked at 14:10 Europe/Berlin, the time of the daily
/// concertation the rates come from.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why 14:10.</b> The rates are fixed at the concertation around 14:10 CET and published around 16:00 CET. Marking
/// the session at the fixing, not the publication, makes a thesis accepted between the two take the next day's rate as
/// its entry, so an author can never be entered at a rate fixed before it published.
/// </para>
/// <para>
/// <b>Source and maintenance.</b> TARGET closing days are New Year's Day, Good Friday, Easter Monday, 1 May,
/// Christmas Day and 26 December (ecb.europa.eu, TARGET holidays). They are transcribed data, not computed, so they
/// must be extended every year. Outside 2026 to 2028 the calendar throws instead of guessing.
/// </para>
/// </remarks>
public static class EcbFxCalendar
{
    /// <summary>The ECB's IANA zone.</summary>
    public const string TimeZoneId = "Europe/Berlin";

    /// <summary>The concertation time, local.</summary>
    public static readonly TimeOnly Fixing = new(14, 10);

    /// <summary>The first date covered.</summary>
    public static readonly DateOnly CoverageFrom = new(2026, 1, 1);

    /// <summary>The last date covered.</summary>
    public static readonly DateOnly CoverageTo = new(2028, 12, 31);

    // Closing days that fall on a weekend are listed too: the list is the published one, unfiltered.
    private static readonly DateOnly[] ClosingDays =
    [
        new(2026, 1, 1), new(2026, 4, 3), new(2026, 4, 6), new(2026, 5, 1), new(2026, 12, 25), new(2026, 12, 26),
        new(2027, 1, 1), new(2027, 3, 26), new(2027, 3, 29), new(2027, 5, 1), new(2027, 12, 25), new(2027, 12, 26),
        new(2028, 1, 1), new(2028, 4, 14), new(2028, 4, 17), new(2028, 5, 1), new(2028, 12, 25), new(2028, 12, 26),
    ];

    /// <summary>The TARGET closing days, as data.</summary>
    public static IReadOnlyList<DateOnly> Holidays => ClosingDays;

    /// <summary>Builds the calendar.</summary>
    public static SessionCalendar Create() =>
        new(
            TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId),
            Fixing,
            tradesWeekends: false,
            ClosingDays,
            new Dictionary<DateOnly, TimeOnly>(),
            CoverageFrom,
            CoverageTo);
}
