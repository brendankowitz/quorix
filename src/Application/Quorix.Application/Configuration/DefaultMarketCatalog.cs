// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Configuration;

/// <summary>
/// The catalog the hosts start with until reference data is stored: the markets the built-in resolvers
/// cover (NYSE, Nasdaq and crypto spot), a seed list of widely held instruments on them, and the context
/// vocabulary the spec lists. Every market is unscored (no licensed price source yet), as the resolvers
/// are. Seed instruments are all treated as above the liquidity floor; there is no liquidity data to
/// tier them by. Theses on instruments outside this list still publish and resolve; they are only left
/// off consensus, the map and instrument pages, as the spec treats illiquid instruments.
/// </summary>
public static class DefaultMarketCatalog
{
    private static readonly InstrumentRef UsBenchmark = InstrumentRef.Create(UsEquityResolver.Nyse, "SPY");

    private static readonly (string Symbol, string Name)[] Nyse =
    [
        ("KO", "Coca-Cola"), ("PG", "Procter & Gamble"), ("JNJ", "Johnson & Johnson"), ("JPM", "JPMorgan Chase"),
        ("V", "Visa"), ("WMT", "Walmart"), ("XOM", "Exxon Mobil"), ("CVX", "Chevron"), ("HD", "Home Depot"),
        ("UNH", "UnitedHealth"), ("DIS", "Walt Disney"), ("BA", "Boeing"), ("CAT", "Caterpillar"), ("MCD", "McDonald's"),
        ("SPY", "SPDR S&P 500 ETF"),
    ];

    private static readonly (string Symbol, string Name)[] Nasdaq =
    [
        ("AAPL", "Apple"), ("MSFT", "Microsoft"), ("NVDA", "Nvidia"), ("AMZN", "Amazon"), ("GOOGL", "Alphabet"),
        ("META", "Meta Platforms"), ("TSLA", "Tesla"), ("AVGO", "Broadcom"), ("COST", "Costco"), ("NFLX", "Netflix"),
        ("AMD", "Advanced Micro Devices"), ("PEP", "PepsiCo"), ("QQQ", "Invesco QQQ Trust"),
    ];

    private static readonly (string Symbol, string Name)[] Crypto =
    [
        ("BTC-USD", "Bitcoin"), ("ETH-USD", "Ether"), ("SOL-USD", "Solana"),
    ];

    /// <summary>The catalog described above.</summary>
    public static MarketCatalog Create() => new()
    {
        Markets =
        [
            new Market(UsEquityResolver.Nyse, "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", null, UsBenchmark, 0),
            new Market(UsEquityResolver.Nasdaq, "Nasdaq", ResolutionMode.DailyClose, "USD", "America/New_York", null, UsBenchmark, 0),
            new Market(CryptoSpotResolver.MarketCode, "Crypto spot", ResolutionMode.FixedUtc, "USD", "UTC", null, InstrumentRef.Create(CryptoSpotResolver.MarketCode, "BTC-USD"), 0),
        ],
        Instruments =
        [
            .. Seed(UsEquityResolver.Nyse, AssetClass.Equity, Nyse),
            .. Seed(UsEquityResolver.Nasdaq, AssetClass.Equity, Nasdaq),
            .. Seed(CryptoSpotResolver.MarketCode, AssetClass.Crypto, Crypto),
        ],

        // The spec's controlled vocabulary. Regime is absent: the platform attaches regime tags.
        Vocabulary = ImmutableDictionary.CreateRange<ContextDimension, ImmutableArray<string>>(
        [
            new(ContextDimension.Market, ["US", "ASX", "LSE", "crypto_spot", "cme_futures", "fx_majors"]),
            new(ContextDimension.AssetClass, ["equity", "crypto", "rates", "commodity", "fx", "prediction"]),
            new(ContextDimension.Sector, ["consumer_staples", "semiconductors", "layer1", "energy"]),
            new(ContextDimension.StrategyKind, ["fundamental_value", "momentum", "carry", "event_driven", "mean_reversion"]),
            new(ContextDimension.Situation, ["earnings", "lockup_expiry", "index_inclusion", "halving", "rate_decision"]),
            new(ContextDimension.Horizon, ["intraday", "days", "weeks", "12m_plus"]),
        ]),
    };

    private static IEnumerable<Instrument> Seed(string market, AssetClass assetClass, IEnumerable<(string Symbol, string Name)> listed) =>
        listed.Select(i => new Instrument(InstrumentRef.Create(market, i.Symbol), assetClass, "USD", LiquidityTier: 1) { Name = i.Name });
}
