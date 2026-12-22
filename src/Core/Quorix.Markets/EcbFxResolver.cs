// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>
/// The ECB's euro reference rates as a market: instruments are <c>ECB:EUR-XXX</c>, priced in units of XXX per euro,
/// and each session is the day's fixing (<see cref="EcbFxCalendar"/>). There is no benchmark, so excess-return claims
/// are not accepted. Cross rates between two non-euro currencies are not instruments: they would be Quorix
/// calculations, not ECB values (A1 section 2).
/// </summary>
public sealed class EcbFxResolver(IPriceSource? priceSource)
    : MarketResolver(
        MarketCode,
        ResolutionMode.DailyClose,
        EcbFxCalendar.Create(),
        priceSource,
        new FixedBenchmark(null),
        fundamentals: null)
{
    public const string MarketCode = "ECB";
}
