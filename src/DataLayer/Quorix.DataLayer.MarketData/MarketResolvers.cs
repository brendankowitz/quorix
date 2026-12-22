// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// The built-in markets with the free sources wired in (Amendment A1): NYSE and Nasdaq with SEC EDGAR fundamentals and
/// no price source (price claims await other verification), crypto spot with no source, and the ECB's euro reference
/// rates. The API and the workers build the same set, so the publish path's expected level and the resolution job agree.
/// </summary>
public static class MarketResolvers
{
    /// <summary>How long one source request may take before it counts as a failure of that source.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The resolvers, sharing one HTTP client (created here: one per process is the recommended use).</summary>
    public static IReadOnlyList<IMarketResolver> Create(MarketDataOptions options, TimeProvider timeProvider) =>
        Create(options, timeProvider, new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(15),
        })
        {
            Timeout = RequestTimeout,
        });

    /// <summary>The resolvers over the given client (tests pass one with a fake handler).</summary>
    public static IReadOnlyList<IMarketResolver> Create(MarketDataOptions options, TimeProvider timeProvider, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(http);
        SecEdgarFundamentalsSource edgar = new(http, options.SecEdgar, timeProvider);
        return
        [
            new UsEquityResolver(UsEquityResolver.Nyse, priceSource: null, edgar),
            new UsEquityResolver(UsEquityResolver.Nasdaq, priceSource: null, edgar),
            new CryptoSpotResolver(priceSource: null),
            new EcbFxResolver(new EcbFxPriceSource(http, options.EcbFx, EcbFxCalendar.Create(), timeProvider)),
        ];
    }
}
