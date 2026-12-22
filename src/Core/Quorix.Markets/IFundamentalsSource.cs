// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>Annual fundamentals (revenue, earnings per share and the like) from one registered source.</summary>
public interface IFundamentalsSource
{
    /// <summary>The registered source, recorded with every official value it supplied.</summary>
    DataSource Source { get; }

    /// <summary>False when the source's flag is off; its claims then become <see cref="ResolutionOutcome.Unavailable"/>.</summary>
    bool Enabled { get; }

    /// <summary>True when the source can supply the metric (see <see cref="FundamentalsMetrics"/>).</summary>
    bool Supports(string metric);

    /// <summary>
    /// The metric for the latest fiscal year ending on or before <paramref name="deadline"/> (see
    /// <see cref="FundamentalsRule.LatestFiscalYearEndingBy"/>), with the time through which every fiscal year ending by
    /// then has been reported. Allow for the reporting lag: a source that has not yet seen a year-end's filing must not
    /// report a watermark at or after that year-end. Null when the source does not cover the instrument at all (an
    /// unknown company, or one that does not report in the source's taxonomy or currency).
    /// </summary>
    Task<FundamentalsReading?> ReadAsync(InstrumentRef instrument, string metric, DateOnly deadline, CancellationToken cancellationToken);
}
