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
    /// The issuer the source knows <paramref name="instrument"/> as, an opaque id of the source's (an EDGAR CIK), from
    /// a ticker map loaded no earlier than <paramref name="notBefore"/> (the thesis's acceptance), or null when it
    /// knows none or more than one. A map loaded before then is reloaded, never used: a ticker reassigned in between
    /// would bind the wrong company. The resolution job binds it to a thesis version near acceptance, so a ticker
    /// reassigned later never moves the version's claims to another company.
    /// </summary>
    Task<string?> IdentifyAsync(InstrumentRef instrument, DateTimeOffset notBefore, CancellationToken cancellationToken);

    /// <summary>
    /// The metric for the latest fiscal year ending on or before <paramref name="deadline"/> (see
    /// <see cref="FundamentalsRule.LatestFiscalYearEndingBy"/>) of the issuer <see cref="IdentifyAsync"/> named, with
    /// the time through which every fiscal year ending by then has been reported, and when the year's result was first
    /// public. Allow for the reporting lag: a source that has not yet seen a year-end's filing must not report a
    /// watermark at or after that year-end, and a year missing between two reported ones holds the watermark before it.
    /// Null only when the source cannot cover the claim: the metric is not one it supports, or the issuer id is not one of
    /// its own. An issuer it knows that has not reported the metric yet (a company before its first annual filing) is a
    /// reading with no point and nothing complete, so the claim waits rather than counting as uncovered.
    /// </summary>
    Task<FundamentalsReading?> ReadAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken);
}
