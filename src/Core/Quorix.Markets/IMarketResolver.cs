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
    /// False when the market has no price source licensed for derived use. Its claims stay unscored: they
    /// are never anything but pending.
    /// </summary>
    bool IsScored { get; }

    IMarketCalendar Calendar { get; }

    /// <summary>The price source, or null when the market has none.</summary>
    IPriceSource? PriceSource { get; }

    IBenchmarkProvider Benchmark { get; }

    /// <summary>The fundamentals source, or null; fundamentals claims then stay pending.</summary>
    IFundamentalsSource? Fundamentals { get; }

    /// <summary>True when the market can judge a claim on the metric (price, return, text, excess return with a benchmark, or a fundamentals metric the source supplies).</summary>
    bool SupportsMetric(InstrumentRef instrument, string metric);

    /// <summary>
    /// The deadline instant for a claim's <c>by</c> date: the close of the last session on or before it
    /// (for a round-the-clock market, that date's 00:00 UTC mark).
    /// </summary>
    DateTimeOffset DeadlineFor(DateOnly by);

    /// <summary>The deadline for a claim whose <c>By</c> is any instant; mapping an already-mapped deadline returns it unchanged.</summary>
    DateTimeOffset DeadlineOf(Claim claim);

    /// <summary>The close that will serve as the entry reference for a thesis accepted at the given time: the first close strictly after it.</summary>
    DateTimeOffset EntryMarkAfter(DateTimeOffset acceptedAt);

    /// <summary>
    /// The server-stamped entry reference: the first close strictly after acceptance. Null while that close
    /// is not yet inside the source's watermark, or when the market is unscored.
    /// </summary>
    Task<PriceObservation?> StampEntryAsync(InstrumentRef instrument, DateTimeOffset acceptedAt, CancellationToken cancellationToken);

    /// <summary>Which data to fetch for the claim.</summary>
    ResolutionNeeds NeedsOf(Claim claim);

    /// <summary>
    /// Judges a claim from the data. Pending until the data's watermark allows a verdict; text claims,
    /// claims without an entry and claims in an unscored market are pending.
    /// <paramref name="asOf"/> is recorded as the resolution time and plays no part in the verdict.
    /// </summary>
    ClaimResolution Resolve(ClaimToResolve item, ResolutionData data, DateTimeOffset asOf);
}
