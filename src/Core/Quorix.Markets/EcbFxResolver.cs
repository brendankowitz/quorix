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

    /// <summary>
    /// The currency an ECB pair is quoted in: <c>XXX</c> for <c>ECB:EUR-XXX</c> (units of XXX per euro), or null for
    /// anything that is not such a pair. The one place a pair is read; whether the ECB publishes the currency is the
    /// source's to say.
    /// </summary>
    public static string? QuoteCurrency(InstrumentRef instrument) =>
        instrument.Market == MarketCode
        && instrument.Symbol is { Length: 7 } symbol
        && symbol.StartsWith("EUR-", StringComparison.Ordinal)
        && symbol[4..] is var currency
        && currency != "EUR"
        && currency.All(char.IsAsciiLetterUpper)
            ? currency
            : null;
}
