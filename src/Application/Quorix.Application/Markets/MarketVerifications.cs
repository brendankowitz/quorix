// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Markets;

/// <summary>
/// How claims on a market or an instrument can be verified, from the enabled sources of the market's resolver, never
/// from what the catalog lists. A market with no resolver has no official source. A source that covers the market counts
/// even when it may not know the instrument: a proposed ticker's issuer is looked up only when a thesis's claims are
/// settled.
/// </summary>
public sealed class MarketVerifications(MarketRegistry markets)
{
    private static readonly MarketSources NoSources = new(new MarketVerification("peer", null, null), [], null);

    /// <summary>For claims on one instrument.</summary>
    public MarketVerification Of(InstrumentRef instrument) =>
        markets.TryGet(instrument.Market, out IMarketResolver? resolver)
            ? Describe(m => resolver.SupportsMetric(instrument, m), m => resolver.OfficialSourceFor(instrument, m)).Verification
            : NoSources.Verification;

    /// <summary>For the market as a whole: an instrument its price source does not cover can have fewer sources (<see cref="Of"/>).</summary>
    public MarketSources OfMarket(string market)
    {
        if (!markets.TryGet(market, out IMarketResolver? resolver))
        {
            return NoSources;
        }

        InstrumentRef? benchmark = resolver.Benchmark.ForMarket;
        DataSource? prices = resolver.IsScored ? resolver.PriceSource!.Source : null;
        return Describe(
            m => m switch
            {
                ClaimMetrics.Price or ClaimMetrics.Return => true,
                ClaimMetrics.ExcessReturn => benchmark is not null,
                _ => resolver.Fundamentals?.Supports(m) == true,
            },
            m => m switch
            {
                ClaimMetrics.Price or ClaimMetrics.Return => prices,
                ClaimMetrics.ExcessReturn => benchmark is { } b && prices is not null && resolver.PriceSource!.Covers(b) ? prices : null,
                _ => resolver.Fundamentals is { Enabled: true } source && source.Supports(m) ? source.Source : null,
            }) with
        { Benchmark = benchmark };
    }

    // Text claims are left out: a jury decides them, whatever the market.
    private static MarketSources Describe(Func<string, bool> supports, Func<string, DataSource?> officialSource)
    {
        string[] metrics = [.. MarketClaimDeadlines.KnownMetrics.Where(m => m != ClaimMetrics.Text && supports(m))];
        string[] official = [.. metrics.Where(m => officialSource(m) is not null)];
        string? fundamentals = official.FirstOrDefault(m => FundamentalsMetrics.All.Contains(m, StringComparer.Ordinal));
        MarketVerification verification = new(
            official.Length == 0 ? "peer" : official.Length == metrics.Length ? "official" : "mixed",
            officialSource(ClaimMetrics.Price)?.Label,
            fundamentals is null ? null : officialSource(fundamentals)!.Label);
        return new MarketSources(verification, official, null);
    }
}
