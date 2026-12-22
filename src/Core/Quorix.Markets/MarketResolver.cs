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

    public bool IsScored => PriceSource is { Enabled: true, Licence.Derived: true };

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

    public DataSource? OfficialSourceFor(InstrumentRef instrument, string metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        return metric switch
        {
            ClaimMetrics.Text => null,
            ClaimMetrics.Price or ClaimMetrics.Return => PricedBy(instrument),
            ClaimMetrics.ExcessReturn => Benchmark.BenchmarkFor(instrument) is { } benchmark && PricedBy(benchmark) is not null ? PricedBy(instrument) : null,
            _ => Fundamentals is { Enabled: true } source && source.Supports(metric) ? source.Source : null,
        };
    }

    // The price source when it may resolve claims on the instrument: enabled, licensed for derived use, covering it.
    private DataSource? PricedBy(InstrumentRef instrument) => IsScored && PriceSource!.Covers(instrument) ? PriceSource.Source : null;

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
        if (PricedBy(instrument) is null)
        {
            return null;
        }

        DateTimeOffset mark = EntryMarkAfter(acceptedAt);
        DateTimeOffset watermark = await PriceSource!.GetDataCompleteThroughAsync(instrument, cancellationToken);
        if (watermark < mark)
        {
            return null;
        }

        if (!PriceSource.ConfirmsHalts)
        {
            // The calendar expects a close at the mark. A source that cannot confirm a halt may simply lack it, and an
            // entry stamped from a later close would be permanent, so nothing is stamped until the mark's close appears.
            foreach (PriceObservation close in await PriceSource.GetClosesAsync(instrument, mark, mark, cancellationToken))
            {
                if (close.At == mark)
                {
                    return close;
                }
            }

            return null;
        }

        // A confirmed halt (or a listing after acceptance): take the instrument's first close after acceptance.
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
        return claim.Metric switch
        {
            ClaimMetrics.Text => ResolutionNeeds.None,
            ClaimMetrics.Price or ClaimMetrics.Return => IsScored ? ResolutionNeeds.Prices : ResolutionNeeds.None,
            ClaimMetrics.ExcessReturn => IsScored ? ResolutionNeeds.Prices | ResolutionNeeds.Benchmark : ResolutionNeeds.None,
            _ => Fundamentals is { Enabled: true } source && source.Supports(claim.Metric) ? ResolutionNeeds.Fundamentals : ResolutionNeeds.None,
        };
    }

    public ClaimResolution Resolve(ClaimToResolve item, ResolutionData data, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(data);
        Claim claim = item.Claim with { By = DeadlineOf(item.Claim) };
        Judgement judged = Judge(claim, item.Instrument, item.Entry, data);
        ClaimVerification verification = judged.Verdict == Verdict.Pending || judged.Source is null
            ? ClaimVerification.Unverified
            : ClaimVerification.ByResolver(judged.Source.Id, judged.Reference, judged.Observed?.At);
        Verdict verdict = verification.Level == VerificationLevel.Official ? judged.Verdict : Verdict.Pending;
        return new ClaimResolution(claim.Id, item.Thesis, verdict, asOf, item.Entry?.Close, verdict == Verdict.Pending ? null : judged.Observed?.Value, verification);
    }

    // A verdict with the observation it rests on, the source that supplied the data and platform text naming the value.
    private sealed record Judgement(Verdict Verdict, MetricObservation? Observed, DataSource? Source, string Reference)
    {
        public static Judgement Pending { get; } = new(Verdict.Pending, null, null, string.Empty);
    }

    private Judgement Judge(Claim claim, InstrumentRef instrument, PriceObservation? entry, ResolutionData data)
    {
        if (claim.IsText || OfficialSourceFor(instrument, claim.Metric) is not { } source)
        {
            return Judgement.Pending;
        }

        switch (claim.Metric)
        {
            case ClaimMetrics.Price or ClaimMetrics.Return:
                if (data.Prices is null || entry is not { } stamped)
                {
                    return Judgement.Pending;
                }

                PriceObservation[] closes = [.. data.Prices.Closes.Where(c => c.At >= stamped.At)];
                Verdict byCloses = ClaimEvaluator.Evaluate(claim, stamped.Close, closes, CompleteWithoutGaps(data.Prices, stamped.At, claim.By));
                MetricObservation[] series = [.. closes.Select(c => new MetricObservation(c.At, claim.Metric == ClaimMetrics.Price ? c.Close.AsMetric() : new MetricValue(ReturnMicros(stamped.Close, c.Close))))];
                MetricObservation? observed = Observed(claim, byCloses, series);
                return new Judgement(byCloses, observed, source, PriceReference(instrument, null, stamped, observed));

            case ClaimMetrics.ExcessReturn:
                if (data.Prices is null || data.Benchmark is null || entry is not { } start || Benchmark.BenchmarkFor(instrument) is not { } benchmark)
                {
                    return Judgement.Pending;
                }

                MetricObservation[] excess = ExcessSeries(start, data.Prices, data.Benchmark);
                DateTimeOffset pricesComplete = CompleteWithoutGaps(data.Prices, start.At, claim.By);
                DateTimeOffset benchmarkComplete = CompleteWithoutGaps(data.Benchmark, start.At, claim.By);
                DateTimeOffset watermark = pricesComplete < benchmarkComplete ? pricesComplete : benchmarkComplete;
                Verdict byExcess = ClaimEvaluator.Evaluate(claim, excess, watermark);
                MetricObservation? beat = Observed(claim, byExcess, excess);
                return new Judgement(byExcess, beat, source, PriceReference(instrument, benchmark, start, beat));

            default:
                return JudgeFundamentals(claim, instrument, data.Fundamentals, source);
        }
    }

    // "NYSE:KO close 2026-03-09 to 2026-03-20", local session dates; the benchmark is named for an excess return.
    private string PriceReference(InstrumentRef instrument, InstrumentRef? benchmark, PriceObservation entry, MetricObservation? observed)
    {
        string against = benchmark is { } b ? $" vs {b}" : string.Empty;
        string to = observed is { } o ? $" to {Calendar.LocalDate(o.At):yyyy-MM-dd}" : string.Empty;
        return $"{instrument}{against} close {Calendar.LocalDate(entry.At):yyyy-MM-dd}{to}";
    }

    private static Judgement JudgeFundamentals(Claim claim, InstrumentRef instrument, FundamentalsReading? reading, DataSource source)
    {
        if (reading is null)
        {
            return Judgement.Pending;
        }

        MetricObservation[] series = reading.Point is { } point
            ? [new MetricObservation(new DateTimeOffset(point.FiscalYearEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), point.Value)]
            : [];
        // A fiscal year is only the latest once the data is complete through the deadline, so a touch claim
        // gets no early verdict from an earlier year: judge by the at rule whatever the claim's test.
        Claim atClaim = claim with { Test = ClaimTest.At };
        Verdict verdict = ClaimEvaluator.Evaluate(atClaim, series, reading.CompleteThrough);
        string reference = reading.Point is { } read
            ? read.Reference ?? $"{instrument} {claim.Metric} fiscal year ended {read.FiscalYearEnd:yyyy-MM-dd}"
            : $"{instrument} {claim.Metric}: no fiscal year reported by the deadline";
        return new Judgement(verdict, Observed(atClaim, verdict, series), source, reference);
    }

    // How far the series can be trusted to be complete for a claim: its watermark, or just before the first session
    // close from the entry to the deadline that the watermark has passed but the series lacks. A source's watermark
    // says only that it has published up to a time, not that it left nothing out, so a missing fixing or close keeps
    // the claim pending rather than letting an earlier close decide it.
    private DateTimeOffset CompleteWithoutGaps(PriceSeries series, DateTimeOffset from, DateTimeOffset deadline)
    {
        if (PriceSource is { ConfirmsHalts: true })
        {
            // The source reports halts, so a missing close is a session the instrument did not trade.
            return series.CompleteThrough;
        }

        DateTimeOffset through = series.CompleteThrough < deadline ? series.CompleteThrough : deadline;
        HashSet<DateTimeOffset> present = [.. series.Closes.Select(c => c.At)];
        // Every step stays at or before the deadline, a session close inside the calendar's coverage.
        for (DateTimeOffset close = from; close <= through;)
        {
            if (!present.Contains(close))
            {
                return close.AddTicks(-1);
            }

            if (close == through)
            {
                break;
            }

            close = Calendar.NextClose(close);
        }

        return series.CompleteThrough;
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

    // The observation that decided the claim: for a supported touch the first that met it, otherwise the last one by the deadline.
    private static MetricObservation? Observed(Claim claim, Verdict verdict, IReadOnlyList<MetricObservation> series)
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
                    return o;
                }
            }
        }

        return byDeadline[^1];
    }
}
