// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// A calendar of one session per day, closing at a fixed local time unless the day is listed as an
/// early close. Covers both exchanges (weekends and holidays closed) and round-the-clock markets
/// (every day a session, mark at 00:00 UTC).
/// </summary>
/// <remarks>
/// The close time must not fall in a daylight-saving gap or overlap (16:00 and 00:00 never do).
/// </remarks>
public sealed class SessionCalendar : IMarketCalendar
{
    private readonly TimeOnly _regularClose;
    private readonly bool _tradesWeekends;
    private readonly HashSet<DateOnly> _holidays;
    private readonly Dictionary<DateOnly, TimeOnly> _earlyCloses;

    public SessionCalendar(
        TimeZoneInfo timeZone,
        TimeOnly regularClose,
        bool tradesWeekends,
        IEnumerable<DateOnly> holidays,
        IReadOnlyDictionary<DateOnly, TimeOnly> earlyCloses,
        DateOnly? coverageFrom,
        DateOnly? coverageTo)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(holidays);
        ArgumentNullException.ThrowIfNull(earlyCloses);
        if (coverageFrom > coverageTo)
        {
            throw new ArgumentException("The calendar's coverage must start on or before it ends.", nameof(coverageFrom));
        }

        TimeZone = timeZone;
        _regularClose = regularClose;
        _tradesWeekends = tradesWeekends;
        _holidays = [.. holidays];
        _earlyCloses = new Dictionary<DateOnly, TimeOnly>(earlyCloses);
        CoverageFrom = coverageFrom;
        CoverageTo = coverageTo;
    }

    /// <summary>A market that trades every day and is marked at 00:00 UTC; the mark for date D is D 00:00 UTC.</summary>
    public static SessionCalendar RoundTheClock() =>
        new(TimeZoneInfo.Utc, TimeOnly.MinValue, tradesWeekends: true, [], new Dictionary<DateOnly, TimeOnly>(), null, null);

    public TimeZoneInfo TimeZone { get; }

    public DateOnly? CoverageFrom { get; }

    public DateOnly? CoverageTo { get; }

    /// <summary>Listed holidays, in date order.</summary>
    public IReadOnlyCollection<DateOnly> Holidays => [.. _holidays.Order()];

    /// <summary>Early-close days with their local close time.</summary>
    public IReadOnlyDictionary<DateOnly, TimeOnly> EarlyCloses => _earlyCloses;

    public DateOnly LocalDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZone).DateTime);

    public bool IsHoliday(DateOnly sessionDate)
    {
        EnsureCovered(sessionDate);
        return _holidays.Contains(sessionDate);
    }

    public bool IsSessionDay(DateOnly sessionDate)
    {
        EnsureCovered(sessionDate);
        bool weekend = sessionDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        return (_tradesWeekends || !weekend) && !_holidays.Contains(sessionDate);
    }

    public DateTimeOffset SessionClose(DateOnly sessionDate)
    {
        if (!IsSessionDay(sessionDate))
        {
            throw new ArgumentException($"{sessionDate:yyyy-MM-dd} is not a session day in this market.", nameof(sessionDate));
        }

        TimeOnly time = _earlyCloses.TryGetValue(sessionDate, out TimeOnly early) ? early : _regularClose;
        DateTime local = sessionDate.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, TimeZone), TimeSpan.Zero);
    }

    public DateOnly LastSessionOnOrBefore(DateOnly sessionDate)
    {
        for (DateOnly day = sessionDate; ; day = day.AddDays(-1))
        {
            if (IsSessionDay(day))
            {
                return day;
            }
        }
    }

    public DateTimeOffset NextClose(DateTimeOffset after)
    {
        // Sessions on earlier local dates closed before this date began, so start at the instant's own date.
        for (DateOnly day = LocalDate(after); ; day = day.AddDays(1))
        {
            if (IsSessionDay(day) && SessionClose(day) > after)
            {
                return SessionClose(day);
            }
        }
    }

    public DateTimeOffset PreviousClose(DateTimeOffset atOrBefore)
    {
        for (DateOnly day = LocalDate(atOrBefore); ; day = day.AddDays(-1))
        {
            if (IsSessionDay(day) && SessionClose(day) <= atOrBefore)
            {
                return SessionClose(day);
            }
        }
    }

    private void EnsureCovered(DateOnly date)
    {
        if (date < CoverageFrom || date > CoverageTo)
        {
            throw new InvalidOperationException(
                $"The market calendar covers {CoverageFrom:yyyy-MM-dd} to {CoverageTo:yyyy-MM-dd} and has no data for {date:yyyy-MM-dd}; add the new year's holidays to the calendar data.");
        }
    }
}
