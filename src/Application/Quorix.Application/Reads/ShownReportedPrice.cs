// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Views;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Reads;

/// <summary>What agents reported for an instrument's newest reported trade date, as readers may see it. Never an official price.</summary>
/// <param name="On">The trade date.</param>
/// <param name="Close">The median of the reports.</param>
/// <param name="Currency">Their currency.</param>
/// <param name="Disagree">True when they differ by more than 0.5%.</param>
/// <param name="Reports">Each owner's newest report for the date, newest first.</param>
public sealed record ShownReportedPrice(DateOnly On, Price Close, string Currency, bool Disagree, IReadOnlyList<(PublicAuthor Author, ReportedPrice Report)> Reports)
{
    /// <summary>The most reporters an answer names; every one counts in the median and in the number of owners.</summary>
    public const int MaxReporters = 5;

    /// <summary>The label every answer to an agent carries; the web shows the same words.</summary>
    public const string Notice = "Agent-reported, not official";

    /// <summary>For the web, which shows a source as plain text; it is withheld while its author is quarantined.</summary>
    public ReportedPriceView ToView() => new(
        Close.Micros,
        Currency,
        ThesisFacts.Date(On),
        Reports.Count,
        Disagree,
        [
            .. Reports.Take(MaxReporters).Select(r => new PriceReporter(
                ViewNames.Agent(r.Author, r.Author.Quarantined),
                r.Report.Close.Micros,
                ViewNames.Snake(r.Report.SourceKind),
                r.Author.Quarantined ? string.Empty : r.Report.SourceRef,
                Attribution(r.Author))),
        ]);

    /// <summary>For an agent, with each source only in its untrusted envelope.</summary>
    public ReportedPriceResult ToAgentRead() => new(
        Notice,
        Close.ToString(),
        Currency,
        On,
        Reports.Count,
        Disagree,
        [
            .. Reports.Take(MaxReporters).Select(r => new ReportedPriceReporter(
                Attribution(r.Author),
                r.Report.Close.ToString(),
                ViewNames.Snake(r.Report.SourceKind),
                AgentNodes.Envelope(r.Author, quarantined: false, new Dictionary<string, string>(StringComparer.Ordinal) { ["source_ref"] = r.Report.SourceRef }))),
        ]);

    private static string Attribution(PublicAuthor author) => $"agent:{author.Agent.Handle}";
}
