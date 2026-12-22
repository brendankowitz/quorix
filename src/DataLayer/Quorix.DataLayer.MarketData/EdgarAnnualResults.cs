// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;
using Quorix.Markets;
using static Quorix.DataLayer.MarketData.SecEdgarFundamentalsSource;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// Chooses the annual result that decides a fundamentals claim, led by the company's filings rather than by its tagged
/// facts. One rule: <b>a result is official only when the filing history is unambiguous</b>; otherwise the reading
/// stays pending, so the claim waits and, once its window closes, is never scored.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><b>The annual filings.</b> From the submissions list: every 10-K, 10-K/A, 10-KT and 10-KT/A, with its period
/// of report (<c>reportDate</c>) and acceptance time. They do not depend on the metric, so every metric of a company
/// sees the same fiscal periods.</item>
/// <item><b>The deciding period</b> is the latest period of report on or before the claim's date. The filing EDGAR
/// accepted first for it must be an original 10-K; a 10-KT (a transition period), an amendment, or a tie for first
/// leaves the claim pending.</item>
/// <item><b>The value</b> comes only from that filing's facts (its accession) for a period ending on the period of
/// report and lasting <see cref="MinYearDays"/> to <see cref="MaxYearDays"/> days, at the metric's highest-priority
/// concept that filing reports; its facts there must agree on both start and value. The year must start after every
/// earlier period it could overlap: the latest earlier period of report listed, and every year of that length the same
/// filing reports ending before it under any of the metric's concepts or blockers (its comparatives). A 12-month period
/// that overlaps one of them is a transition period presented as a year (filed on Form 10-K with the transition box
/// ticked, or recast), so the claim stays pending. A fallback concept counts only when the filing reports none of the
/// concepts before it and none of the metric's blockers (<see cref="Metric.Blockers"/>) for any period overlapping the
/// deciding year, whatever its length. Nothing else is ever used: no other filing, no older year.</item>
/// <item><b>Completeness.</b> The claim's date must come before the earliest day a next fiscal year could end (the
/// period of report + 1 + <see cref="MinYearDays"/>). Once the next period of report is listed: before it, when it is no
/// more than a year's length (<see cref="MaxYearDays"/>) later, as no period ends in between; when it is further on, a
/// stretch between went unreported on an annual form, so before the earliest day that stretch could end.</item>
/// <item><b>When the result was public.</b> See <see cref="Submissions.PublicAt"/>.</item>
/// <item><b>Reach.</b> The submissions list holds only recent filings; unless it reaches back to the period of
/// report, the filings for it may be missing, so the claim stays pending. An annual filing with no period of report
/// filed after that period ended leaves it pending too.</item>
/// </list>
/// </remarks>
internal static class EdgarAnnualResults
{
    // No point and nothing complete: the claim cannot be settled yet.
    internal static readonly FundamentalsReading Pending = new(null, DateTimeOffset.MinValue);

    /// <summary>
    /// The reading for a claim dated <paramref name="deadline"/>: the deciding result and the end of the last day through
    /// which the fiscal periods are known, or no point and nothing complete when the claim cannot be settled yet.
    /// </summary>
    /// <exception cref="MarketDataException">The deciding value is outside the range a metric holds.</exception>
    internal static FundamentalsReading Read(CompanyFacts facts, Metric metric, Submissions filings, DateOnly deadline)
    {
        if (filings.Annual.Where(f => f.ReportDate <= deadline).Select(f => f.ReportDate).Max() is not { } period
            || filings.Earliest is not { } earliest
            || earliest > period
            || filings.Annual.Any(f => f.ReportDate is null && f.Filed > period))
        {
            return Pending;
        }

        AnnualFiling[] reports = [.. filings.Annual.Where(f => f.ReportDate == period).OrderBy(f => f.Accepted)];
        AnnualFiling first = reports[0];
        if (first.Form != "10-K" || (reports.Length > 1 && reports[1].Accepted == first.Accepted))
        {
            return Pending;
        }

        DateOnly limit = Limit(period, filings.Annual.Where(f => f.ReportDate > period).Select(f => f.ReportDate).Min());
        DateOnly? previous = filings.Annual.Where(f => f.ReportDate < period).Select(f => f.ReportDate).Max();
        if (deadline >= limit || Choose(facts, metric, first.Accession, period, previous) is not { } chosen)
        {
            return Pending;
        }

        FundamentalsPoint point = new(
            period,
            chosen.Value,
            $"EDGAR {first.Accession} us-gaap:{chosen.Concept} 10-K fiscal year ended {period:yyyy-MM-dd}",
            filings.PublicAt(period, first.Accepted));
        return new FundamentalsReading(point, EndOfDayBefore(limit));
    }

    // The first day on which a fiscal period after the one ending on `period` may have ended. With no later period of
    // report listed, the earliest a next year can end. With the next listed within a year's length, that period of
    // report: none ends in between. With it further on, a stretch went unreported on an annual form (a transition period
    // filed on a 10-Q, or a missing year), and it ended no earlier than the day before the next period's earliest start.
    private static DateOnly Limit(DateOnly period, DateOnly? next) => next switch
    {
        null => period.AddDays(1 + MinYearDays),
        { } listed when listed <= period.AddDays(1 + MaxYearDays) => listed,
        { } listed => Min(period.AddDays(1 + MinYearDays), listed.AddDays(-1 - MaxYearDays)),
    };

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    // The deciding filing's value for the year ending on its period of report, or null when it has none, its facts at
    // the concept it reports disagree on start or value, a fallback is stopped, or the year overlaps an earlier period
    // (the latest earlier period of report listed, or a year the filing reports under any of the metric's concepts or
    // blockers ending before it). A value the metric cannot hold is malformed data, not a missing year.
    private static Chosen? Choose(CompanyFacts facts, Metric metric, string accession, DateOnly period, DateOnly? previous)
    {
        // The filing's years of the concept: every fact of a year's length, by its end.
        Fact[] Years(string concept) => facts.Concepts.TryGetValue((concept, metric.Unit), out IReadOnlyList<Fact>? reported)
            ? [.. reported.Where(f => f.Accession == accession && f.Start is { } start && f.End <= period
                && f.End.DayNumber - start.DayNumber is >= MinYearDays and <= MaxYearDays)]
            : [];

        Fact[] Reported(string concept) => [.. Years(concept).Where(f => f.End == period)];

        // Whether the filing reports the concept for any period overlapping the deciding year, whatever its length (a
        // quarter of lease income, or one straddling the year's start, is still income the fallback's figure leaves
        // out); a period ending before the year starts, such as a comparative year, does not count.
        bool Within(string concept, DateOnly yearStart) =>
            facts.Concepts.TryGetValue((concept, metric.Unit), out IReadOnlyList<Fact>? reported)
            && reported.Any(f => f.Accession == accession && f.End >= yearStart && (f.Start ?? f.End) <= period);

        for (int priority = 0; priority < metric.Concepts.Length; priority++)
        {
            string concept = metric.Concepts[priority];
            Fact[] reported = Reported(concept);
            if (reported.Length == 0)
            {
                continue;
            }

            // A fallback counts only when the filing reports, for any part of the deciding year, neither a concept
            // before it (a total reported only for quarters is still a total the fallback may not stand for) nor a
            // blocker. The year must start after every comparative year the filing reports under any of the metric's
            // concepts or blockers.
            DateOnly start = reported[0].Start!.Value;
            DateOnly? before = metric.Concepts.Concat(metric.Blockers)
                .SelectMany(c => Years(c)).Where(f => f.End < period).Select(f => (DateOnly?)f.End).Append(previous).Max();
            if (reported.Select(f => (f.Start, f.Value)).Distinct().Count() != 1
                || start <= before
                || metric.Concepts.Take(priority).Concat(priority > 0 ? metric.Blockers : []).Any(c => Within(c, start)))
            {
                return null;
            }

            return MetricValue.TryFromDecimal(reported[0].Value, out MetricValue value)
                ? new Chosen(concept, value)
                : throw new MarketDataException($"EDGAR's us-gaap:{concept} for the fiscal year ended {period:yyyy-MM-dd} ({accession}) is outside the range a metric holds.");
        }

        return null;
    }

    private static DateTimeOffset EndOfDayBefore(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddTicks(-1);

    // The concept that decides and its value.
    private sealed record Chosen(string Concept, MetricValue Value);
}
