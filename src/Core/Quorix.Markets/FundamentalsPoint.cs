// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Markets;

/// <summary>A fundamentals value for the fiscal year that ended on <paramref name="FiscalYearEnd"/>.</summary>
public readonly record struct FundamentalsPoint(DateOnly FiscalYearEnd, MetricValue Value);
