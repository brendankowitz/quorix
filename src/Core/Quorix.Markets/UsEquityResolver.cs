// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>
/// A US exchange (NYSE or Nasdaq): resolves on the daily close at 16:00 America/New_York, benchmark SPY.
/// Without a price source licensed for derived use, claims stay unscored.
/// </summary>
public sealed class UsEquityResolver(string code, IPriceSource? priceSource, IFundamentalsSource? fundamentals = null)
    : MarketResolver(
        code,
        ResolutionMode.DailyClose,
        UsEquityCalendar.Create(),
        priceSource,
        new FixedBenchmark(InstrumentRef.Create("NYSE", "SPY")),
        fundamentals)
{
    public const string Nyse = "NYSE";

    public const string Nasdaq = "NASDAQ";
}
