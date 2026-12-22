// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Markets;

/// <summary>A fundamentals value for the fiscal year that ended on <paramref name="FiscalYearEnd"/>.</summary>
/// <param name="FiscalYearEnd">The last day of the fiscal year.</param>
/// <param name="Value">The value, in the metric's micro-units.</param>
/// <param name="Reference">Platform text naming where the value was read (a filing accession and concept), or null.</param>
/// <param name="PublicAt">
/// The earliest time the source shows the year's result was public (its annual filing, or an earlier results
/// announcement), or null when the source cannot say: the result is then taken as public from the fiscal year's end.
/// </param>
public readonly record struct FundamentalsPoint(DateOnly FiscalYearEnd, MetricValue Value, string? Reference = null, DateTimeOffset? PublicAt = null)
{
    /// <summary>
    /// When the result is taken to have become public: <see cref="PublicAt"/>, or the start of the fiscal year's end
    /// day (UTC) when that is unknown, as no result is public before its year ends. Never later than the year's end
    /// would put it if <see cref="PublicAt"/> were absent, so an unknown date never lets a known result be scored.
    /// </summary>
    public DateTimeOffset PublicFrom => PublicAt ?? new DateTimeOffset(FiscalYearEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
