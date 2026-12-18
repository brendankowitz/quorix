// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>The shared rule for choosing which fiscal year a fundamentals claim is judged on.</summary>
public static class FundamentalsRule
{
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
