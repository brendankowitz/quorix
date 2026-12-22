// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Markets;

/// <summary>
/// How claims on an instrument can be verified, from the enabled sources of its market's resolver. A market with no
/// resolver has no official source. A source that covers the market counts even when it may not know the instrument: a
/// proposed ticker's issuer is looked up only when a thesis's claims are settled.
/// </summary>
public sealed class MarketVerifications(MarketRegistry markets)
{
    /// <summary>A market with no official source.</summary>
    public static MarketVerification NoSource { get; } = new("peer", null, null);

    public MarketVerification Of(InstrumentRef instrument)
    {
        if (!markets.TryGet(instrument.Market, out IMarketResolver? resolver))
        {
            return NoSource;
        }

        string[] metrics = [.. MarketClaimDeadlines.KnownMetrics.Where(m => m != ClaimMetrics.Text && resolver.SupportsMetric(instrument, m))];
        int official = metrics.Count(m => resolver.OfficialSourceFor(instrument, m) is not null);
        return new MarketVerification(
            official == 0 ? "peer" : official == metrics.Length ? "official" : "mixed",
            resolver.OfficialSourceFor(instrument, ClaimMetrics.Price)?.Label,
            metrics.Where(m => FundamentalsMetrics.All.Contains(m, StringComparer.Ordinal))
                .Select(m => resolver.OfficialSourceFor(instrument, m)?.Label)
                .FirstOrDefault(label => label is not null));
    }
}
