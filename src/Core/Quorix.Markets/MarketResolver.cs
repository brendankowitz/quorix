// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Numerics;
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
/// A claim's <c>By</c> must already be the deadline from <see cref="DeadlineFor(DateOnly, string)"/>, mapped and
/// stored when the thesis is published; <see cref="DeadlineOf"/> rejects any other instant. A fundamentals claim's
/// deadline is the end of its calendar date, kept apart from session closes, so a date on a weekend or holiday still
/// counts a fiscal year ending that day (<see cref="FiscalCutoffOf"/>).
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

    public DataSource? OfficialSourceFor(InstrumentRef instrument, Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return FundamentalsMetrics.HasJudgeableTest(claim) ? OfficialSourceFor(instrument, claim.Metric) : null;
    }

    // The price source when it may resolve claims on the instrument: enabled, licensed for derived use, covering it.
    private DataSource? PricedBy(InstrumentRef instrument) => IsScored && PriceSource!.Covers(instrument) ? PriceSource.Source : null;

    public DateTimeOffset DeadlineFor(DateOnly by) =>
        Mode == ResolutionMode.FixedUtc
            ? Calendar.SessionClose(by.AddDays(1))
            : Calendar.SessionClose(Calendar.LastSessionOnOrBefore(by));

    public DateTimeOffset DeadlineFor(DateOnly by, string metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        DateTimeOffset session = DeadlineFor(by);
        return IsFundamentals(metric) ? EndOfDate(by) : session;
    }

    public DateOnly? FiscalCutoffOf(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return IsFundamentals(claim.Metric) ? DateOnly.FromDateTime(claim.By.UtcDateTime.AddTicks(-1)) : null;
    }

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
        if (FiscalCutoffOf(claim) is { } cutoff)
        {
            if (EndOfDate(cutoff) != claim.By)
            {
                throw new ArgumentException(
                    $"The fundamentals claim's deadline {claim.By:O} is not the end of a calendar date; map the by date with DeadlineFor(by, metric) when the thesis is published.",
                    nameof(claim));
            }

            return claim.By;
        }

        DateOnly day = Calendar.LocalDate(claim.By);
        if (!Calendar.IsSessionDay(day) || Calendar.SessionClose(day) != claim.By)
        {
            throw new ArgumentException(
                $"The claim's deadline {claim.By:O} is not a session close of market '{Code}'; map the by date with DeadlineFor when the thesis is published and store that instant.",
                nameof(claim));
        }

        return claim.By;
    }

    private static bool IsFundamentals(string metric) => FundamentalsMetrics.All.Contains(metric, StringComparer.Ordinal);

    // 00:00 UTC after the date: the deadline of a claim about the date itself.
    private static DateTimeOffset EndOfDate(DateOnly date) => new(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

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
            _ => Fundamentals is { Enabled: true } source && source.Supports(claim.Metric) && FundamentalsMetrics.HasJudgeableTest(claim)
                ? ResolutionNeeds.Fundamentals
                : ResolutionNeeds.None,
        };
    }

    public ClaimResolution Resolve(ClaimToResolve item, ResolutionData data, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(data);
        Claim claim = item.Claim with { By = DeadlineOf(item.Claim) };
        Judgement judged = Judge(claim, item.Instrument, item.Entry, item.AcceptedAt, data, asOf);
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

    private Judgement Judge(Claim claim, InstrumentRef instrument, PriceObservation? entry, DateTimeOffset? acceptedAt, ResolutionData data, DateTimeOffset asOf)
    {
        if (claim.IsText || OfficialSourceFor(instrument, claim) is not { } source)
        {
            return Judgement.Pending;
        }

        switch (claim.Metric)
        {
            case ClaimMetrics.Price or ClaimMetrics.Return:
                if (data.Prices is null || entry is not { } stamped || ClaimCondition.Of(claim) is not { } condition)
                {
                    return Judgement.Pending;
                }

                PriceObservation[] closes = [.. data.Prices.Closes.Where(c => c.At >= stamped.At)];
                DateTimeOffset complete = CompleteWithoutGaps(data.Prices, stamped.At, claim.By);
                bool isReturn = claim.Metric == ClaimMetrics.Return;
                if (isReturn && stamped.Close.Micros <= 0)
                {
                    // No return from a non-positive entry: nothing can decide the claim.
                    return new Judgement(complete < claim.By ? Verdict.Pending : Verdict.Inconclusive, null, source, PriceReference(instrument, null, stamped, null));
                }

                // Each close is judged exactly; the value shown is the close, or the return truncated to micro-units.
                Point[] points =
                [
                    .. closes.Select(c => new Point(
                        new MetricObservation(c.At, isReturn ? new MetricValue(ReturnMicros(stamped.Close, c.Close)) : c.Close.AsMetric()),
                        isReturn ? ClaimEvaluator.ReturnMeets(condition, stamped.Close, c.Close) : condition.IsMetBy(c.Close.AsMetric()))),
                ];
                return Decide(condition, points, complete, source, observed => PriceReference(instrument, null, stamped, observed));

            case ClaimMetrics.ExcessReturn:
                if (data.Prices is null || data.Benchmark is null || entry is not { } start || Benchmark.BenchmarkFor(instrument) is not { } benchmark
                    || ClaimCondition.Of(claim) is not { } excessCondition)
                {
                    return Judgement.Pending;
                }

                Point[] excess = ExcessPoints(excessCondition, start, data.Prices, data.Benchmark);
                DateTimeOffset pricesComplete = CompleteWithoutGaps(data.Prices, start.At, claim.By);
                DateTimeOffset benchmarkComplete = CompleteWithoutGaps(data.Benchmark, start.At, claim.By);
                DateTimeOffset watermark = pricesComplete < benchmarkComplete ? pricesComplete : benchmarkComplete;
                return Decide(excessCondition, excess, watermark, source, observed => PriceReference(instrument, benchmark, start, observed));

            default:
                return JudgeFundamentals(claim, instrument, acceptedAt, data.Fundamentals, source, asOf);
        }
    }

    // "NYSE:KO close 2026-03-09 to 2026-03-20", local session dates; the benchmark is named for an excess return.
    private string PriceReference(InstrumentRef instrument, InstrumentRef? benchmark, PriceObservation entry, MetricObservation? observed)
    {
        string against = benchmark is { } b ? $" vs {b}" : string.Empty;
        string to = observed is { } o ? $" to {Calendar.LocalDate(o.At):yyyy-MM-dd}" : string.Empty;
        return $"{instrument}{against} close {Calendar.LocalDate(entry.At):yyyy-MM-dd}{to}";
    }

    private static Judgement JudgeFundamentals(Claim claim, InstrumentRef instrument, DateTimeOffset? acceptedAt, FundamentalsReading? reading, DataSource source, DateTimeOffset asOf)
    {
        if (reading is null || acceptedAt is not { } accepted)
        {
            return Judgement.Pending;
        }

        // The claim is about the fiscal years ending on or before its calendar date: judged through the end of that
        // date, one tick before its deadline (00:00 UTC on the next date), so data complete through the date decides it.
        claim = claim with { By = claim.By.AddTicks(-1) };

        // A result already public when the thesis was accepted is no prediction: once the data is complete, the claim
        // is decided as inconclusive, which is final and never scored, whatever the value.
        if (reading.Point is { } known && known.PublicFrom <= accepted && reading.CompleteThrough >= claim.By)
        {
            string filed = known.Reference ?? $"{instrument} {claim.Metric} fiscal year ended {known.FiscalYearEnd:yyyy-MM-dd}";
            return new Judgement(Verdict.Inconclusive, null, source, $"{filed}: public {known.PublicFrom:yyyy-MM-dd HH:mm} UTC, before the thesis was accepted");
        }

        // Not known to be public yet, but a results release made on or before acceptance may not be listed yet (its
        // 8-K is due days later): a result is scored only once every such release must be listed, and stays pending,
        // looked at again, until then. Only claims due soon after acceptance wait.
        if (reading.Point is not null && asOf < FundamentalsRule.ScoredFrom(accepted))
        {
            return Judgement.Pending;
        }

        MetricObservation[] series = reading.Point is { } point
            ? [new MetricObservation(new DateTimeOffset(point.FiscalYearEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), point.Value)]
            : [];
        // A fiscal year is only the latest once the data is complete through the deadline, so a touch claim
        // gets no early verdict from an earlier year: judge by the at rule whatever the claim's test.
        if (ClaimCondition.Of(claim with { Test = ClaimTest.At }) is not { } condition)
        {
            return Judgement.Pending;
        }

        string reference = reading.Point is { } read
            ? read.Reference ?? $"{instrument} {claim.Metric} fiscal year ended {read.FiscalYearEnd:yyyy-MM-dd}"
            : $"{instrument} {claim.Metric}: no fiscal year reported by the deadline";
        return Decide(condition, [.. series.Select(o => new Point(o, condition.IsMetBy(o.Value)))], reading.CompleteThrough, source, _ => reference);
    }

    // An observation as shown (its value rounded to micro-units where it is a ratio) and whether it meets the
    // condition, decided exactly.
    private readonly record struct Point(MetricObservation Shown, bool Meets);

    // The verdict and the observation that decided it, chosen by the same exact test.
    private static Judgement Decide(ClaimCondition condition, Point[] points, DateTimeOffset complete, DataSource source, Func<MetricObservation?, string> reference)
    {
        Verdict verdict = ClaimEvaluator.Evaluate(condition, points, p => p.Shown.At, p => p.Meets, complete, out int deciding);
        MetricObservation? observed = deciding < 0 ? null : points[deciding].Shown;
        return new Judgement(verdict, observed, source, reference(observed));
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

    // The instrument's return minus the benchmark's, on closes both have, from the entry onward. Each is judged
    // exactly: (c - e) / e - (bc - be) / be OP t  <=>  ((c - e) * be - (bc - be) * e) * 1e6 OP t * e * be, both entries
    // positive. None without positive entries for both, as a return needs one.
    private static Point[] ExcessPoints(ClaimCondition condition, PriceObservation entry, PriceSeries prices, PriceSeries benchmark)
    {
        Dictionary<DateTimeOffset, Price> benchmarkCloses = [];
        foreach (PriceObservation close in benchmark.Closes)
        {
            benchmarkCloses[close.At] = close.Close;
        }

        if (!benchmarkCloses.TryGetValue(entry.At, out Price benchmarkEntry) || entry.Close.Micros <= 0 || benchmarkEntry.Micros <= 0)
        {
            return [];
        }

        BigInteger e = entry.Close.Micros;
        BigInteger be = benchmarkEntry.Micros;
        BigInteger target = condition.Target.Micros * e * be;
        List<Point> excess = [];
        foreach (PriceObservation close in prices.Closes.Where(c => c.At >= entry.At))
        {
            if (benchmarkCloses.TryGetValue(close.At, out Price benchmarkClose))
            {
                BigInteger observed = (((close.Close.Micros - e) * be) - ((benchmarkClose.Micros - be) * e)) * PerUnit;
                // Shown as the exact difference truncated once toward zero, so it agrees with the test above.
                MetricValue shown = new(Clamp(BigInteger.Divide(observed, e * be)));
                excess.Add(new Point(new MetricObservation(close.At, shown), condition.Op.Holds(observed.CompareTo(target))));
            }
        }

        return [.. excess];
    }

    // (close - entry) / entry in micro-units, truncated toward zero and clamped to the long range (an extreme
    // ratio still compares correctly against any representable target). A non-positive entry has no return.
    private static long ReturnMicros(Price entry, Price close) => Clamp(WideReturnMicros(entry, close));

    // The unclamped return, truncated toward zero.
    private static Int128 WideReturnMicros(Price entry, Price close) =>
        entry.Micros <= 0 ? 0 : ((Int128)close.Micros - entry.Micros) * PerUnit / entry.Micros;

    private static long Clamp(Int128 value) =>
        value > long.MaxValue ? long.MaxValue : value < long.MinValue ? long.MinValue : (long)value;

    private static long Clamp(BigInteger value) =>
        value > long.MaxValue ? long.MaxValue : value < long.MinValue ? long.MinValue : (long)value;
}
