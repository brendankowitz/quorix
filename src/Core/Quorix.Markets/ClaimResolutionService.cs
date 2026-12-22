// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>
/// Dispatches a batch of due claims to their resolvers (Amendment A1, section 7) and says, for each, whether it was
/// <see cref="ResolutionOutcome.Resolved"/> officially, is <see cref="ResolutionOutcome.NotYetAvailable"/> from a
/// source that covers it, or is <see cref="ResolutionOutcome.Unavailable"/> because no enabled source covers its
/// instrument and metric. Groups by market and fetches each instrument's closes and watermark once for all its
/// claims. Does no storage I/O: the caller loads the claims (with their stamped entries) and persists the outcomes.
/// </summary>
/// <remarks>
/// A source that throws fails the whole call; the caller retries (queue delivery and jobs are at least once, and
/// resolutions are idempotent). Outcomes come back grouped by market, in input order within a market. A claim whose
/// stored deadline its market cannot map is a <see cref="ResolutionFailure"/>: the stored row is wrong, not the data.
/// </remarks>
public sealed class ClaimResolutionService(MarketRegistry registry)
{
    public async Task<ResolutionBatch> ResolveAsync(IReadOnlyCollection<ClaimToResolve> claims, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        List<ClaimOutcome> outcomes = [];
        List<ResolutionFailure> failures = [];

        foreach (IGrouping<string, ClaimToResolve> market in claims.GroupBy(c => c.Instrument.Market, StringComparer.Ordinal))
        {
            if (!registry.TryGet(market.Key, out IMarketResolver? resolver))
            {
                outcomes.AddRange(market.Select(c => ClaimOutcome.Unavailable(c.Claim.Id, c.Thesis, $"Market {market.Key} has no resolver.")));
                continue;
            }

            // A claim whose deadline the market cannot map fails alone; the rest of the batch still resolves.
            List<ClaimToResolve> covered = [];
            foreach (ClaimToResolve item in market)
            {
                try
                {
                    resolver.DeadlineOf(item.Claim);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    failures.Add(new ResolutionFailure(item.Claim.Id, ex.Message));
                    continue;
                }

                if (resolver.OfficialSourceFor(item.Instrument, item.Claim) is null)
                {
                    outcomes.Add(ClaimOutcome.Unavailable(item.Claim.Id, item.Thesis, item.Claim.IsText
                        ? "A text claim is decided by a jury, not a resolver."
                        : $"No enabled source covers {item.Instrument} for this metric."));
                }
                else
                {
                    covered.Add(item);
                }
            }

            outcomes.AddRange(await ResolveMarketAsync(resolver, covered, asOf, cancellationToken));
        }

        return new ResolutionBatch(outcomes, failures);
    }

    // Every item here has an official source for its instrument and metric.
    private static async Task<List<ClaimOutcome>> ResolveMarketAsync(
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

        Dictionary<(string, string, DateOnly), FundamentalsReading?> readings = [];
        List<ClaimOutcome> outcomes = [];
        foreach (ClaimToResolve item in items)
        {
            ResolutionNeeds needs = resolver.NeedsOf(item.Claim);
            if (needs.HasFlag(ResolutionNeeds.Prices) && item.Entry is null)
            {
                outcomes.Add(ClaimOutcome.NotYetAvailable(item.Claim.Id, item.Thesis, "The entry reference is not stamped yet: the source has no close after acceptance."));
                continue;
            }

            FundamentalsReading? fundamentals = null;
            if (needs.HasFlag(ResolutionNeeds.Fundamentals))
            {
                if (item.Issuer is not { } issuer)
                {
                    // Bound near acceptance or never: today's ticker map may name another company.
                    outcomes.Add(ClaimOutcome.Unavailable(item.Claim.Id, item.Thesis, $"No issuer of {item.Instrument} was established when the thesis was accepted."));
                    continue;
                }

                // The calendar date the claim was dated by, not a session's: a fiscal year ending on a weekend or
                // holiday is the one the author asked about.
                DateOnly deadline = resolver.FiscalCutoffOf(item.Claim) ?? resolver.Calendar.LocalDate(resolver.DeadlineOf(item.Claim));
                (string, string, DateOnly) key = (issuer, item.Claim.Metric, deadline);
                if (!readings.TryGetValue(key, out fundamentals))
                {
                    fundamentals = readings[key] = await resolver.Fundamentals!.ReadAsync(issuer, item.Claim.Metric, deadline, cancellationToken);
                }

                if (fundamentals is null)
                {
                    outcomes.Add(ClaimOutcome.Unavailable(item.Claim.Id, item.Thesis, $"The fundamentals source does not cover {item.Instrument}."));
                    continue;
                }
            }

            PriceSeries? prices = series.GetValueOrDefault(item.Instrument);
            PriceSeries? benchmark = resolver.Benchmark.BenchmarkFor(item.Instrument) is { } b ? series.GetValueOrDefault(b) : null;
            ClaimResolution resolution = resolver.Resolve(item, new ResolutionData(prices, benchmark, fundamentals), asOf);
            outcomes.Add(resolution.Verdict == Verdict.Pending
                ? ClaimOutcome.NotYetAvailable(item.Claim.Id, item.Thesis, "The source's data is not yet complete through the claim's deadline.")
                : ClaimOutcome.Resolved(resolution));
        }

        return outcomes;
    }

    private static void Widen(Dictionary<InstrumentRef, (DateTimeOffset From, DateTimeOffset To)> windows, InstrumentRef instrument, DateTimeOffset from, DateTimeOffset to)
    {
        windows[instrument] = windows.TryGetValue(instrument, out (DateTimeOffset From, DateTimeOffset To) w)
            ? (from < w.From ? from : w.From, to > w.To ? to : w.To)
            : (from, to);
    }
}
