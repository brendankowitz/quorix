// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>The shared rule for choosing which fiscal year a fundamentals claim is judged on.</summary>
public static class FundamentalsRule
{
    /// <summary>
    /// How many whole UTC days after the day a thesis was accepted a fundamentals result that would be scored waits, so
    /// that every results release made on or before acceptance is listed with the source before the claim is scored.
    /// Form 8-K (General Instruction B.1) gives a registrant four business days after the release to furnish an item
    /// 2.02 report, counted from the first business day when the release falls on a weekend or holiday. Over
    /// 2025–2028 that is at most 7 calendar days with federal holidays, and 11 when the SEC also closes on 24 and 26
    /// December and the day after Thanksgiving, as it has by executive order; EDGAR accepts filings until 22:00 US
    /// Eastern, early the next UTC day. 14 days covers that with room for an unscheduled closure. A release furnished
    /// later than the rule allows is not seen: an accepted limit.
    /// </summary>
    public const int ReleaseListingDays = 14;

    /// <summary>
    /// When a fundamentals result of a thesis accepted at <paramref name="acceptedAt"/> may be scored: the start of the
    /// UTC day <see cref="ReleaseListingDays"/> days after the acceptance day.
    /// </summary>
    public static DateTimeOffset ScoredFrom(DateTimeOffset acceptedAt) =>
        new(DateOnly.FromDateTime(acceptedAt.UtcDateTime).AddDays(ReleaseListingDays).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>The point with the latest fiscal year-end on or before the deadline, or null when none qualifies.</summary>
    public static FundamentalsPoint? LatestFiscalYearEndingBy(IEnumerable<FundamentalsPoint> points, DateOnly deadline)
    {
        ArgumentNullException.ThrowIfNull(points);
        FundamentalsPoint? best = null;
        foreach (FundamentalsPoint point in points)
        {
            if (point.FiscalYearEnd <= deadline && (best is null || point.FiscalYearEnd > best.Value.FiscalYearEnd))
            {
                best = point;
            }
        }

        return best;
    }
}
