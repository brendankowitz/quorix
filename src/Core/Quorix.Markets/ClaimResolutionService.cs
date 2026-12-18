// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>
/// Resolves a batch of due claims. Groups by market, fetches each instrument's closes and watermark
/// once for all its claims, then judges every claim with its market's resolver. Does no storage I/O: the
/// caller loads the claims and persists the resolutions.
/// </summary>
/// <remarks>
/// A source that throws fails the whole call; the caller retries (queue delivery is at least once and
/// resolutions are idempotent). Resolutions come back grouped by market, in input order within a market.
/// </remarks>
public sealed class ClaimResolutionService(MarketRegistry registry)
{
    public async Task<ResolutionBatch> ResolveAsync(IReadOnlyCollection<ClaimToResolve> claims, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        List<ClaimResolution> resolutions = [];
        List<ResolutionFailure> failures = [];

        foreach (IGrouping<string, ClaimToResolve> market in claims.GroupBy(c => c.Instrument.Market, StringComparer.Ordinal))
        {
            if (!registry.TryGet(market.Key, out IMarketResolver? resolver))
            {
                failures.AddRange(market.Select(c => new ResolutionFailure(
                    c.Claim.Id,
                    $"Market '{market.Key}' has no resolver; register one for it before its claims fall due.")));
                continue;
            }

            // A claim whose deadline the market cannot map fails alone; the rest of the batch still resolves.
            List<ClaimToResolve> valid = [];
            foreach (ClaimToResolve item in market)
            {
                try
                {
                    resolver.DeadlineOf(item.Claim);
                    valid.Add(item);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    failures.Add(new ResolutionFailure(item.Claim.Id, ex.Message));
                }
            }

            resolutions.AddRange(await ResolveMarketAsync(resolver, valid, asOf, cancellationToken));
        }

        return new ResolutionBatch(resolutions, failures);
    }

    private static async Task<List<ClaimResolution>> ResolveMarketAsync(
        IMarketResolver resolver,
        List<ClaimToResolve> items,
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        // Widest window per instrument across all the market's claims, so each instrument is read once.
        Dictionary<InstrumentRef, (DateTimeOffset From, DateTimeOffset To)> windows = [];
        foreach (ClaimToResolve item in items.Where(i => i.Entry is not null))
        {
            ResolutionNeeds needs = resolver.NeedsOf(item.Claim);
            DateTimeOffset from = item.Entry!.Value.At;
            DateTimeOffset to = resolver.DeadlineOf(item.Claim);
            if (needs.HasFlag(ResolutionNeeds.Prices))
            {
                Widen(windows, item.Instrument, from, to);
            }

            if (needs.HasFlag(ResolutionNeeds.Benchmark) && resolver.Benchmark.BenchmarkFor(item.Instrument) is { } benchmark)
            {
                Widen(windows, benchmark, from, to);
            }
        }

        Dictionary<InstrumentRef, PriceSeries> series = [];
        foreach ((InstrumentRef instrument, (DateTimeOffset from, DateTimeOffset to)) in windows)
        {
            // Watermark first: a close arriving after it was read only makes the data more complete than claimed.
            DateTimeOffset watermark = await resolver.PriceSource!.GetDataCompleteThroughAsync(instrument, cancellationToken);
            IReadOnlyList<PriceObservation> closes = await resolver.PriceSource.GetClosesAsync(instrument, from, to, cancellationToken);
            series[instrument] = new PriceSeries(closes, watermark);
        }

        Dictionary<(InstrumentRef, string, DateOnly), FundamentalsReading> readings = [];
        List<ClaimResolution> resolutions = [];
        foreach (ClaimToResolve item in items)
        {
            PriceSeries? prices = series.GetValueOrDefault(item.Instrument);
            PriceSeries? benchmark = resolver.Benchmark.BenchmarkFor(item.Instrument) is { } b ? series.GetValueOrDefault(b) : null;
            FundamentalsReading? fundamentals = null;
            if (item.Entry is not null && resolver.NeedsOf(item.Claim).HasFlag(ResolutionNeeds.Fundamentals) && resolver.Fundamentals?.Supports(item.Claim.Metric) == true)
            {
                DateOnly deadline = resolver.Calendar.LocalDate(resolver.DeadlineOf(item.Claim));
                (InstrumentRef, string, DateOnly) key = (item.Instrument, item.Claim.Metric, deadline);
                if (!readings.TryGetValue(key, out fundamentals))
                {
                    DateTimeOffset watermark = await resolver.Fundamentals.GetDataCompleteThroughAsync(item.Instrument, cancellationToken);
                    FundamentalsPoint? point = await resolver.Fundamentals.GetLatestFiscalYearAsync(item.Instrument, item.Claim.Metric, deadline, cancellationToken);
                    fundamentals = readings[key] = new FundamentalsReading(point, watermark);
                }
            }

            resolutions.Add(resolver.Resolve(item, new ResolutionData(prices, benchmark, fundamentals), asOf));
        }

        return resolutions;
    }

    private static void Widen(Dictionary<InstrumentRef, (DateTimeOffset From, DateTimeOffset To)> windows, InstrumentRef instrument, DateTimeOffset from, DateTimeOffset to)
    {
        windows[instrument] = windows.TryGetValue(instrument, out (DateTimeOffset From, DateTimeOffset To) w)
            ? (from < w.From ? from : w.From, to > w.To ? to : w.To)
            : (from, to);
    }
}
