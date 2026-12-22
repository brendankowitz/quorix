// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>
/// Everything Quorix knows about one market: its calendar, price source, benchmark and metrics. The
/// resolver judges claims from data it is handed and never reads the clock; the data's watermark, not
/// the wall clock, decides when a verdict is final (INV-4).
/// </summary>
public interface IMarketResolver
{
    /// <summary>The market code, for example <c>NYSE</c>.</summary>
    string Code { get; }

    /// <summary>Whether the market resolves on a daily close or at a fixed UTC mark.</summary>
    ResolutionMode Mode { get; }

    /// <summary>
    /// True when the market has an enabled price source licensed for derived use, so its price, return and excess
    /// return claims can be resolved officially. Fundamentals claims depend on <see cref="Fundamentals"/> instead.
    /// </summary>
    bool IsScored { get; }

    IMarketCalendar Calendar { get; }

    /// <summary>The price source, or null when the market has none.</summary>
    IPriceSource? PriceSource { get; }

    IBenchmarkProvider Benchmark { get; }

    /// <summary>The fundamentals source, or null; fundamentals claims then have no official source.</summary>
    IFundamentalsSource? Fundamentals { get; }

    /// <summary>
    /// The enabled source that can resolve a claim on the instrument and metric officially, or null when none can
    /// (A1 section 7: such a claim awaits other verification). Text claims have none: a jury decides them. A pure
    /// check with no I/O, so the publish path can work out the expected verification level.
    /// </summary>
    DataSource? OfficialSourceFor(InstrumentRef instrument, string metric);

    /// <summary>
    /// As <see cref="OfficialSourceFor(InstrumentRef, string)"/> for the claim's metric, and null too when the claim
    /// states a test its metric cannot be judged by (<see cref="FundamentalsMetrics.HasJudgeableTest"/>).
    /// </summary>
    DataSource? OfficialSourceFor(InstrumentRef instrument, Claim claim);

    /// <summary>True when the market can judge a claim on the metric (price, return, text, excess return with a benchmark, or a fundamentals metric the source supplies).</summary>
    bool SupportsMetric(InstrumentRef instrument, string metric);

    /// <summary>
    /// The deadline instant for a price, return or text claim's <c>by</c> date. Call it once, when the thesis is published, and
    /// persist the instant as the claim's <c>By</c>. A daily-close market gives the close of the last session
    /// on or before the date; a round-the-clock market includes the whole day, so the mark at 00:00 UTC on the
    /// next date.
    /// </summary>
    /// <exception cref="InvalidOperationException">The date is outside the market calendar's data; check <see cref="CoversDate"/> first.</exception>
    DateTimeOffset DeadlineFor(DateOnly by);

    /// <summary>
    /// The deadline instant for a claim on <paramref name="metric"/> dated <paramref name="by"/>: as
    /// <see cref="DeadlineFor(DateOnly)"/> for price, return and text claims. A fundamentals claim is about the fiscal
    /// years that end by the calendar date itself, whether or not the market trades that day, so its deadline is the
    /// end of that date (00:00 UTC on the next date); the date is recovered by <see cref="FiscalCutoffOf"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The date is outside the market calendar's data.</exception>
    DateTimeOffset DeadlineFor(DateOnly by, string metric);

    /// <summary>
    /// The calendar date a fundamentals claim was dated by (the latest fiscal year ending on or before it decides), from
    /// its stored deadline; null for any other claim.
    /// </summary>
    DateOnly? FiscalCutoffOf(Claim claim);

    /// <summary>True when <see cref="DeadlineFor(DateOnly)"/> can map the date, so a publish check can reject a <c>by</c> the calendar does not cover.</summary>
    bool CoversDate(DateOnly by);

    /// <summary>
    /// The claim's stored deadline, validated: <c>By</c> must be a session close or mark of this market, as
    /// produced by <see cref="DeadlineFor(DateOnly)"/>, or for a fundamentals claim the end of a calendar date
    /// (<see cref="DeadlineFor(DateOnly, string)"/>). A mis-mapped instant could resolve a session early.
    /// </summary>
    /// <exception cref="ArgumentException"><c>By</c> is not a session close or mark of this market.</exception>
    /// <exception cref="InvalidOperationException"><c>By</c> is outside the market calendar's data.</exception>
    DateTimeOffset DeadlineOf(Claim claim);

    /// <summary>The close that will serve as the entry reference for a thesis accepted at the given time: the first close strictly after it.</summary>
    DateTimeOffset EntryMarkAfter(DateTimeOffset acceptedAt);

    /// <summary>
    /// The server-stamped entry reference: the close at the first session after acceptance (<see cref="EntryMarkAfter"/>),
    /// or, only from a source that confirms halts (<see cref="IPriceSource.ConfirmsHalts"/>), the first close after
    /// acceptance when the instrument was halted at the mark. Null while that close is not yet inside the source's
    /// watermark, while a source that cannot confirm a halt lacks the mark's close, or when the market is unscored.
    /// </summary>
    Task<PriceObservation?> StampEntryAsync(InstrumentRef instrument, DateTimeOffset acceptedAt, CancellationToken cancellationToken);

    /// <summary>Which data to fetch for the claim.</summary>
    ResolutionNeeds NeedsOf(Claim claim);

    /// <summary>
    /// Judges a claim from the data. Pending (and unverified) until the data's watermark allows a verdict; text claims,
    /// price claims without an entry and claims no enabled source covers are pending. A final verdict is official, with
    /// the source's attribution id, a reference to the value read and when it was observed.
    /// <paramref name="asOf"/> is recorded as the resolution time and plays no part in the verdict.
    /// </summary>
    ClaimResolution Resolve(ClaimToResolve item, ResolutionData data, DateTimeOffset asOf);
}
