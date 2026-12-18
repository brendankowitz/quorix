// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Claims;

/// <summary>The rule that pairs claims for peer scoring.</summary>
public static class ComparableClaims
{
    /// <summary>
    /// True when the claims share instrument and metric and their windows overlap by at least half of
    /// the longer window (so each window is at least half covered by the other). Symmetric.
    /// Two zero-length windows are comparable only when they are the same instant.
    /// </summary>
    public static bool AreComparable(ClaimWindow a, ClaimWindow b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Instrument != b.Instrument || !string.Equals(a.Metric, b.Metric, StringComparison.Ordinal))
        {
            return false;
        }

        TimeSpan longer = Max(Length(a), Length(b));
        if (longer == TimeSpan.Zero)
        {
            return a.Start == b.Start;
        }

        DateTimeOffset start = a.Start > b.Start ? a.Start : b.Start;
        DateTimeOffset end = a.End < b.End ? a.End : b.End;
        TimeSpan overlap = Max(end - start, TimeSpan.Zero);
        return overlap.Ticks * 2 >= longer.Ticks;
    }

    private static TimeSpan Length(ClaimWindow window) => Max(window.End - window.Start, TimeSpan.Zero);

    private static TimeSpan Max(TimeSpan x, TimeSpan y) => x > y ? x : y;
}
