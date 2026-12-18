// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>
/// Crypto spot pairs, which trade around the clock: resolves at the fixed 00:00 UTC mark of each date and
/// measures excess return against BTC-USD. Without a price source licensed for derived use, claims stay unscored.
/// </summary>
public sealed class CryptoSpotResolver(IPriceSource? priceSource)
    : MarketResolver(
        MarketCode,
        ResolutionMode.FixedUtc,
        SessionCalendar.RoundTheClock(),
        priceSource,
        new FixedBenchmark(InstrumentRef.Create(MarketCode, "BTC-USD")),
        fundamentals: null)
{
    public const string MarketCode = "CRYPTO";
}
