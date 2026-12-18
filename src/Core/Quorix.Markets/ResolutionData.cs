// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>The market data a resolver judges one claim from. A part the claim does not need may be null.</summary>
public sealed record ResolutionData(PriceSeries? Prices, PriceSeries? Benchmark, FundamentalsReading? Fundamentals)
{
    /// <summary>No data at all: every claim that needs data stays pending.</summary>
    public static ResolutionData Empty { get; } = new(null, null, null);
}
