// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>Annual fundamentals (revenue, earnings per share and the like) from a licensed provider.</summary>
public interface IFundamentalsSource
{
    /// <summary>True when the source can supply the metric.</summary>
    bool Supports(string metric);

    /// <summary>
    /// The time through which all fiscal years ending by that time have been reported. Allow for the
    /// reporting lag: a source that has not yet seen a year-end's filing must not report a watermark
    /// at or after that year-end.
    /// </summary>
    Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken);

    /// <summary>
    /// The metric for the latest fiscal year ending on or before <paramref name="deadline"/>, or null when
    /// none is reported (see <see cref="FundamentalsRule.LatestFiscalYearEndingBy"/>).
    /// </summary>
    Task<FundamentalsPoint?> GetLatestFiscalYearAsync(InstrumentRef instrument, string metric, DateOnly deadline, CancellationToken cancellationToken);
}
