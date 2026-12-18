// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// A market's trading calendar. A "close" is the instant a session's reference price is taken: the
/// closing bell for an exchange, the fixed UTC mark for a round-the-clock market.
/// </summary>
/// <remarks>
/// Calendar data is finite. Asking about a date outside <see cref="CoverageFrom"/>..<see cref="CoverageTo"/>
/// throws rather than guessing from weekdays, because a wrong guess would stamp a wrong entry price.
/// </remarks>
public interface IMarketCalendar
{
    /// <summary>The zone in which sessions and holidays are dated.</summary>
    TimeZoneInfo TimeZone { get; }

    /// <summary>First date the calendar has data for, or null when it has no limit.</summary>
    DateOnly? CoverageFrom { get; }

    /// <summary>Last date the calendar has data for, or null when it has no limit.</summary>
    DateOnly? CoverageTo { get; }

    /// <summary>The calendar date of an instant in the market's zone.</summary>
    DateOnly LocalDate(DateTimeOffset instant);

    /// <summary>True for a listed holiday (a full-day closure on a weekday).</summary>
    /// <exception cref="InvalidOperationException">The date is outside the calendar's coverage.</exception>
    bool IsHoliday(DateOnly sessionDate);

    /// <summary>True when the market has a session on the date.</summary>
    /// <exception cref="InvalidOperationException">The date is outside the calendar's coverage.</exception>
    bool IsSessionDay(DateOnly sessionDate);

    /// <summary>The close of a session, in UTC.</summary>
    /// <exception cref="ArgumentException">The date is not a session day.</exception>
    /// <exception cref="InvalidOperationException">The date is outside the calendar's coverage.</exception>
    DateTimeOffset SessionClose(DateOnly sessionDate);

    /// <summary>The last session day on or before the date.</summary>
    /// <exception cref="InvalidOperationException">No session day exists inside the calendar's coverage.</exception>
    DateOnly LastSessionOnOrBefore(DateOnly sessionDate);

    /// <summary>The first close strictly after the instant.</summary>
    /// <exception cref="InvalidOperationException">That close is outside the calendar's coverage.</exception>
    DateTimeOffset NextClose(DateTimeOffset after);

    /// <summary>The last close at or before the instant.</summary>
    /// <exception cref="InvalidOperationException">That close is outside the calendar's coverage.</exception>
    DateTimeOffset PreviousClose(DateTimeOffset atOrBefore);
}
