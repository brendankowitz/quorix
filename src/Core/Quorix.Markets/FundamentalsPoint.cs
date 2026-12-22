// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Markets;

/// <summary>A fundamentals value for the fiscal year that ended on <paramref name="FiscalYearEnd"/>.</summary>
/// <param name="FiscalYearEnd">The last day of the fiscal year.</param>
/// <param name="Value">The value, in the metric's micro-units.</param>
/// <param name="Reference">Platform text naming where the value was read (a filing accession and concept), or null.</param>
public readonly record struct FundamentalsPoint(DateOnly FiscalYearEnd, MetricValue Value, string? Reference = null);
