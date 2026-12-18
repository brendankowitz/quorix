// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Markets;

/// <summary>
/// The resolution rules shared by every market, parameterised by calendar, price source and benchmark.
/// A market that needs different rules implements <see cref="IMarketResolver"/> itself.
/// </summary>
/// <remarks>
/// <para>
/// A claim is judged on closes from its entry reference onward: closes before acceptance cannot touch a
/// target. A return is <c>(close - entry) / entry</c>; an excess return is the instrument's return minus the
/// benchmark's return over the same window, both truncated toward zero to a millionth (the metric is
/// micro-units), so excess-return claims are decided to six decimal places. <see cref="ClaimResolution.Observed"/>
/// for a return claim is that truncated figure, for display; the verdict of a plain return claim uses exact
/// arithmetic in <see cref="ClaimEvaluator"/>.
/// </para>
/// <para>
/// A claim's <c>By</c> must already be the deadline from <see cref="DeadlineFor"/>, mapped and stored when the
/// thesis is published; <see cref="DeadlineOf"/> rejects any other instant.
/// </para>
/// <para>
/// The verdict comes from <see cref="ClaimEvaluator"/> with the source's watermark as
/// <c>dataCompleteThrough</c>. For excess returns the watermark is the earlier of the instrument's and the
/// benchmark's.
/// </para>
/// </remarks>
public class MarketResolver : IMarketResolver
{
    private const long PerUnit = 1_000_000;

    public MarketResolver(
        string code,
        ResolutionMode mode,
        IMarketCalendar calendar,
        IPriceSource? priceSource,
        IBenchmarkProvider benchmark,
        IFundamentalsSource? fundamentals)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(benchmark);
        Code = code;
        Mode = mode;
        Calendar = calendar;
        PriceSource = priceSource;
        Benchmark = benchmark;
        Fundamentals = fundamentals;
    }

    public string Code { get; }

    public ResolutionMode Mode { get; }

    public bool IsScored => PriceSource is { Licence.Derived: true };

    public IMarketCalendar Calendar { get; }

    public IPriceSource? PriceSource { get; }

    public IBenchmarkProvider Benchmark { get; }

    public IFundamentalsSource? Fundamentals { get; }

    public bool SupportsMetric(InstrumentRef instrument, string metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        return metric switch
        {
            ClaimMetrics.Price or ClaimMetrics.Return or ClaimMetrics.Text => true,
            ClaimMetrics.ExcessReturn => Benchmark.BenchmarkFor(instrument) is not null,
            _ => Fundamentals?.Supports(metric) == true,
        };
    }

    public DateTimeOffset DeadlineFor(DateOnly by) =>
        Mode == ResolutionMode.FixedUtc
            ? Calendar.SessionClose(by.AddDays(1))
            : Calendar.SessionClose(Calendar.LastSessionOnOrBefore(by));

    public bool CoversDate(DateOnly by)
    {
        try
        {
            DeadlineFor(by);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public DateTimeOffset DeadlineOf(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        DateOnly day = Calendar.LocalDate(claim.By);
        if (!Calendar.IsSessionDay(day) || Calendar.SessionClose(day) != claim.By)
        {
            throw new ArgumentException(
                $"The claim's deadline {claim.By:O} is not a session close of market '{Code}'; map the by date with DeadlineFor when the thesis is published and store that instant.",
                nameof(claim));
        }

        return claim.By;
    }

    public DateTimeOffset EntryMarkAfter(DateTimeOffset acceptedAt) => Calendar.NextClose(acceptedAt);

    public async Task<PriceObservation?> StampEntryAsync(InstrumentRef instrument, DateTimeOffset acceptedAt, CancellationToken cancellationToken)
    {
        if (!IsScored || PriceSource is null)
        {
            return null;
        }

        DateTimeOffset mark = EntryMarkAfter(acceptedAt);
        DateTimeOffset watermark = await PriceSource.GetDataCompleteThroughAsync(instrument, cancellationToken);
        if (watermark < mark)
        {
            return null;
        }

        // The instrument may not have closed on the mark (a halt, or listing later): take its first close after acceptance.
        DateTimeOffset to = watermark < mark.AddDays(7) ? watermark : mark.AddDays(7);
        IReadOnlyList<PriceObservation> closes = await PriceSource.GetClosesAsync(instrument, mark, to, cancellationToken);
        PriceObservation? entry = FirstCloseAfter(acceptedAt, closes);
        if (entry is null && watermark > to)
        {
            // A long halt: the first close after acceptance is beyond the short window but inside the data.
            closes = await PriceSource.GetClosesAsync(instrument, mark, watermark, cancellationToken);
            entry = FirstCloseAfter(acceptedAt, closes);
        }

        return entry;
    }

    /// <summary>The earliest close strictly after the instant, or null.</summary>
    public static PriceObservation? FirstCloseAfter(DateTimeOffset acceptedAt, IEnumerable<PriceObservation> closes)
    {
        ArgumentNullException.ThrowIfNull(closes);
        PriceObservation? first = null;
        foreach (PriceObservation close in closes)
        {
            if (close.At > acceptedAt && (first is null || close.At < first.Value.At))
            {
                first = close;
            }
        }

        return first;
    }

    public ResolutionNeeds NeedsOf(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (!IsScored || claim.IsText)
        {
            return ResolutionNeeds.None;
        }

        return claim.Metric switch
        {
            ClaimMetrics.Price or ClaimMetrics.Return => ResolutionNeeds.Prices,
            ClaimMetrics.ExcessReturn => ResolutionNeeds.Prices | ResolutionNeeds.Benchmark,
            _ => ResolutionNeeds.Fundamentals,
        };
    }

    public ClaimResolution Resolve(ClaimToResolve item, ResolutionData data, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(data);
        Claim claim = item.Claim with { By = DeadlineOf(item.Claim) };
        (Verdict verdict, MetricValue? observed) = Judge(claim, item.Instrument, item.Entry, data);
        return new ClaimResolution(claim.Id, item.Thesis, verdict, asOf, item.Entry?.Close, observed);
    }

    private (Verdict Verdict, MetricValue? Observed) Judge(Claim claim, InstrumentRef instrument, PriceObservation? entry, ResolutionData data)
    {
        if (!IsScored || claim.IsText || entry is not { } stamped)
        {
            return (Verdict.Pending, null);
        }

        switch (claim.Metric)
        {
            case ClaimMetrics.Price or ClaimMetrics.Return:
                if (data.Prices is null)
                {
                    return (Verdict.Pending, null);
                }

                PriceObservation[] closes = [.. data.Prices.Closes.Where(c => c.At >= stamped.At)];
                Verdict byCloses = ClaimEvaluator.Evaluate(claim, stamped.Close, closes, data.Prices.CompleteThrough);
                MetricObservation[] series = [.. closes.Select(c => new MetricObservation(c.At, claim.Metric == ClaimMetrics.Price ? c.Close.AsMetric() : new MetricValue(ReturnMicros(stamped.Close, c.Close))))];
                return (byCloses, Observed(claim, byCloses, series));

            case ClaimMetrics.ExcessReturn:
                if (Benchmark.BenchmarkFor(instrument) is null)
                {
                    return (Verdict.Inconclusive, null);
                }

                if (data.Prices is null || data.Benchmark is null)
                {
                    return (Verdict.Pending, null);
                }

                MetricObservation[] excess = ExcessSeries(stamped, data.Prices, data.Benchmark);
                DateTimeOffset watermark = data.Prices.CompleteThrough < data.Benchmark.CompleteThrough ? data.Prices.CompleteThrough : data.Benchmark.CompleteThrough;
                Verdict byExcess = ClaimEvaluator.Evaluate(claim, excess, watermark);
                return (byExcess, Observed(claim, byExcess, excess));

            default:
                return JudgeFundamentals(claim, data.Fundamentals);
        }
    }

    private static (Verdict Verdict, MetricValue? Observed) JudgeFundamentals(Claim claim, FundamentalsReading? reading)
    {
        if (reading is null)
        {
            return (Verdict.Pending, null);
        }

        MetricObservation[] series = reading.Point is { } point
            ? [new MetricObservation(new DateTimeOffset(point.FiscalYearEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), point.Value)]
            : [];
        // A fiscal year is only the latest once the data is complete through the deadline, so a touch claim
        // gets no early verdict from an earlier year: judge by the at rule whatever the claim's test.
        Claim atClaim = claim with { Test = ClaimTest.At };
        Verdict verdict = ClaimEvaluator.Evaluate(atClaim, series, reading.CompleteThrough);
        return (verdict, Observed(atClaim, verdict, series));
    }

    // The instrument's return minus the benchmark's, on closes both have, from the entry onward.
    private static MetricObservation[] ExcessSeries(PriceObservation entry, PriceSeries prices, PriceSeries benchmark)
    {
        Dictionary<DateTimeOffset, Price> benchmarkCloses = [];
        foreach (PriceObservation close in benchmark.Closes)
        {
            benchmarkCloses[close.At] = close.Close;
        }

        if (!benchmarkCloses.TryGetValue(entry.At, out Price benchmarkEntry))
        {
            return [];
        }

        List<MetricObservation> excess = [];
        foreach (PriceObservation close in prices.Closes.Where(c => c.At >= entry.At))
        {
            if (benchmarkCloses.TryGetValue(close.At, out Price benchmarkClose))
            {
                excess.Add(new MetricObservation(close.At, new MetricValue(Clamp(WideReturnMicros(entry.Close, close.Close) - WideReturnMicros(benchmarkEntry, benchmarkClose)))));
            }
        }

        return [.. excess];
    }

    // (close - entry) / entry in micro-units, truncated toward zero and clamped to the long range (an extreme
    // ratio still compares correctly against any representable target). A non-positive entry has no return.
    private static long ReturnMicros(Price entry, Price close) => Clamp(WideReturnMicros(entry, close));

    // The unclamped return, so differences (excess returns) are taken before any clamping.
    private static Int128 WideReturnMicros(Price entry, Price close) =>
        entry.Micros <= 0 ? 0 : ((Int128)close.Micros - entry.Micros) * PerUnit / entry.Micros;

    private static long Clamp(Int128 value) =>
        value > long.MaxValue ? long.MaxValue : value < long.MinValue ? long.MinValue : (long)value;

    // The value that decided the claim: for a supported touch the first observation that met it, otherwise the last one by the deadline.
    private static MetricValue? Observed(Claim claim, Verdict verdict, IReadOnlyList<MetricObservation> series)
    {
        if (verdict is Verdict.Pending or Verdict.Inconclusive)
        {
            return null;
        }

        ClaimCondition condition = ClaimCondition.Of(claim)!;
        List<MetricObservation> byDeadline = [.. series.Where(o => o.At <= condition.Deadline).OrderBy(o => o.At)];
        if (byDeadline.Count == 0)
        {
            return null;
        }

        if (verdict == Verdict.Supported && condition.Test == ClaimTest.Touch)
        {
            foreach (MetricObservation o in byDeadline)
            {
                if (condition.IsMetBy(o.Value))
                {
                    return o.Value;
                }
            }
        }

        return byDeadline[^1].Value;
    }
}
