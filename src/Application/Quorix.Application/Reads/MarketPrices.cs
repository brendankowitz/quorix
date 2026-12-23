// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Markets;

namespace Quorix.Application.Reads;

/// <summary>
/// Prices readers may see. A market's closes and entry references are returned only when its price source's licence
/// allows display (<see cref="PriceLicence.Display"/>); otherwise reads leave them out, as if the market had no prices.
/// A claim's deciding value follows its own rule (<c>ClaimVerifications.Describe</c>: <see cref="PriceLicence.ShowsObservation"/>). Closes come only from inside the source's watermark.
/// </summary>
public sealed class MarketPrices(MarketRegistry markets)
{
    /// <summary>True when the market has a price source whose licence allows prices to be shown.</summary>
    public bool CanDisplay(string market) => Source(market) is not null;

    /// <summary>The oldest trade date, in days before the market's today, that a price report may be for and that is shown.</summary>
    public const int MaxReportAgeDays = 7;

    /// <summary>
    /// True when the market has an official price source, whether or not its prices may be shown: agents then report none
    /// for it, and those they reported before are not shown.
    /// </summary>
    public bool HasSource(string market) => markets.TryGet(market, out IMarketResolver? resolver) && resolver.PriceSource is not null;

    /// <summary>
    /// True for a trade date that is over and at most <see cref="MaxReportAgeDays"/> old, by the market's own time zone, or
    /// by UTC for a market Quorix has no calendar for. Whether the market traded that day is not checked.
    /// </summary>
    public bool TakesReportsFor(string market, DateOnly tradeDate, DateTimeOffset now)
    {
        DateOnly today = markets.TryGet(market, out IMarketResolver? resolver) ? resolver.Calendar.LocalDate(now) : DateOnly.FromDateTime(now.UtcDateTime);
        return tradeDate < today && tradeDate.DayNumber >= today.DayNumber - MaxReportAgeDays;
    }

    /// <summary>
    /// The stamped entry's close, when the market's price source may show prices and is the source that supplied it
    /// (<see cref="DataSource.Supplied"/>, the rule claim values follow too); otherwise null, so a replacement source's
    /// rights never expose another source's entry.
    /// </summary>
    public PriceObservation? ShownEntry(string market, StampedEntry? entry) =>
        entry is not null && Source(market) is { } source && source.Source.Supplied(entry.Source) ? entry.Observation : null;

    /// <summary>
    /// Closes from <paramref name="first"/> to <paramref name="last"/>, oldest first, cut at the source's
    /// watermark; empty when the market's prices may not be shown.
    /// </summary>
    public async Task<IReadOnlyList<PriceObservation>> ClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken)
    {
        if (Source(instrument.Market) is not { } source)
        {
            return [];
        }

        DateTimeOffset watermark = await source.GetDataCompleteThroughAsync(instrument, cancellationToken);
        DateTimeOffset to = watermark < last ? watermark : last;
        return to < first ? [] : await source.GetClosesAsync(instrument, first, to, cancellationToken);
    }

    private IPriceSource? Source(string market) =>
        markets.TryGet(market, out IMarketResolver? resolver) && resolver.PriceSource is { Licence.Display: true } source ? source : null;
}
