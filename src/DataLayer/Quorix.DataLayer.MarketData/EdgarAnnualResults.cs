// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;
using Quorix.Markets;
using static Quorix.DataLayer.MarketData.SecEdgarFundamentalsSource;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// Chooses the annual result that decides a fundamentals claim from a company's XBRL facts and its filings list, under
/// one rule: <b>a result is official only when the filing history is unambiguous</b>. Wherever it is not, the reading
/// stays pending (its watermark stops before the claim's deadline), so the claim waits and, once its window closes,
/// is never scored.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><b>Annual periods.</b> A fact is an annual period when it comes from a 10-K or 10-K/A, has <c>fp</c> FY and
/// runs <see cref="MinYearDays"/> to <see cref="MaxYearDays"/> days from its start to its end. That length limit is
/// applied here once and nowhere else. 52/53-week years (363 or 370 days) fall inside it, and no other tolerance is
/// used: such years still start the day after the last one ended. A period first reported on a transition report
/// (10-KT, 10-KT/A) stays a transition period, though a later 10-K repeats it as a fiscal year; a fiscal year a later
/// transition report repeats stays a year. "First" is the order that picks a year's deciding filing (below): when an
/// annual and a transition report of the period share its earliest filing date and their acceptance order is unknown,
/// the period is ambiguous: it decides nothing as a year and bounds the watermark as a transition period.</item>
/// <item><b>Which filing decides.</b> For each period end, the facts of the filing reported first decide, whichever
/// concept they use. Filings are ordered by filing date; filings that share the earliest date are ordered by EDGAR's
/// acceptance time, from the submissions list. If any of them is not on the list, or two were accepted at the same
/// time, the order is unknown and the year is ambiguous. Concept priority applies only within that one filing. If its
/// facts at the top concept disagree, or reports of the year disagree on its start, the year is ambiguous too.</item>
/// <item><b>The year chain.</b> The deciding year is the last annual period ending by the deadline. It must be
/// unambiguous and must not overlap any other annual period. From it, the chain walks forward while each next year
/// starts the day after the last one ended. It stops at a gap, an overlap or a short period: a non-annual period from
/// an annual report (10-K, 10-K/A) that starts the day after the chain's year ended and has no annual year of its own
/// beside it. Once the chain stops at year E, every fiscal period ending before a day X is known:
/// <list type="bullet">
/// <item>with nothing after E, X = E + 1 + <see cref="MinYearDays"/>, the earliest day a year after E could end;</item>
/// <item>at a gap, X is also no later than the day before the next year starts, when the unreported stretch ends;</item>
/// <item>at a short period, X is also no later than the day that period ends;</item>
/// <item>at an overlap, or a next year whose reports disagree on its start, X = E + 1: nothing after E is known.</item>
/// </list>
/// Apart from the chain, every reported transition period (from a 10-KT or 10-KT/A, first reported on one, or
/// ambiguous) that
/// ends after the deciding year is a fiscal period after it, wherever it starts (the day after, after a gap, or
/// overlapping the year): X is also no later than the day the first of them ends. The watermark is the end of the day
/// before X.</item>
/// <item><b>When the result was public.</b> See <see cref="Submissions.PublicAt"/>.</item>
/// </list>
/// A transition period is seen only once its report is filed. Until then a claim across it can settle on the last
/// full year. That is an accepted limit.
/// </remarks>
internal static class EdgarAnnualResults
{
    private static readonly FundamentalsReading Pending = new(null, DateTimeOffset.MinValue);

    /// <summary>
    /// The reading for a claim due by <paramref name="deadline"/>. It has no point and nothing complete when no
    /// unambiguous year decides yet.
    /// </summary>
    /// <exception cref="MarketDataException">A chosen value is outside the range a metric holds.</exception>
    internal static FundamentalsReading Read(CompanyFacts facts, string unit, string[] concepts, Submissions filings, DateOnly deadline)
    {
        List<Candidate> reported = Candidates(facts, unit, concepts, filings);
        List<Year> years = Years(reported, filings);
        int deciding = years.FindLastIndex(y => y.End <= deadline);
        if (deciding < 0 || years[deciding] is not { Chosen: { } chosen } year || !year.OneStart || years.Any(other => !ReferenceEquals(other, year) && Overlap(other, year)))
        {
            return Pending;
        }

        FundamentalsPoint point = new(
            year.End,
            chosen.Value,
            $"EDGAR {chosen.Fact.Accession} us-gaap:{chosen.Concept} {chosen.Fact.Form} fiscal year ended {year.End:yyyy-MM-dd}",
            filings.PublicAt(year.End, chosen.Fact.Accession));
        List<Stretch> stretches = Stretches(reported, years);
        DateTimeOffset complete = Chain(years, deciding, [.. stretches.Where(s => !s.TransitionReport)]);

        // Transition periods after the deciding year: those of transition reports, and years that may have been one.
        DateOnly[] transitionsAfter =
        [
            .. stretches.Where(s => s.TransitionReport).Select(s => s.End)
                .Concat(reported.Where(c => c.Annual && c.Transition).Select(c => c.Fact.End))
                .Where(end => end > year.End),
        ];
        if (transitionsAfter.Length > 0 && EndOfDayBefore(transitionsAfter.Min()) is var bound && bound < complete)
        {
            complete = bound;
        }

        return new FundamentalsReading(point, complete);
    }

    /// <summary>The end of the last day on which no fiscal year after the one ending <paramref name="latest"/> can end.</summary>
    internal static DateTimeOffset CompleteThrough(DateOnly latest) => EndOfDayBefore(latest.AddDays(1 + MinYearDays));

    // Every fact of the metric's concepts in its unit from an annual or transition report, with the concept's priority.
    private static List<Candidate> Candidates(CompanyFacts facts, string unit, string[] concepts, Submissions filings)
    {
        List<Candidate> candidates = [];
        for (int priority = 0; priority < concepts.Length; priority++)
        {
            if (facts.Concepts.TryGetValue((concepts[priority], unit), out IReadOnlyList<Fact>? reported))
            {
                candidates.AddRange(reported
                    .Where(f => f.Start is not null && f.Form is "10-K" or "10-K/A" or "10-KT" or "10-KT/A")
                    .Select(f => new Candidate(f, priority, concepts[priority], IsAnnual(f), IsTransitionReport(f))));
            }
        }

        // A period is what its first report made it, by the same order that picks a year's deciding filing: one first
        // reported as a transition is no fiscal year when a later 10-K repeats it as one. When a transition report and
        // an annual report share the earliest filing date and their order is unknown, the period may be either: it is
        // ambiguous, so its facts keep their form (an annual one still makes a year, which then decides nothing) and
        // count as a transition period too, bounding the watermark as one would.
        Dictionary<(DateOnly, DateOnly), bool> transitions = [];
        foreach (IGrouping<(DateOnly, DateOnly), Candidate> period in candidates.GroupBy(c => (c.Fact.Start!.Value, c.Fact.End)))
        {
            DateOnly earliest = period.Min(c => c.Fact.Filed);
            Candidate[] first = [.. period.Where(c => c.Fact.Filed == earliest)];
            if (!first.Any(c => c.Transition))
            {
                continue;
            }

            bool? transition = first.All(c => c.Transition) ? true
                : FirstFiling(first, filings) is { } accession ? first.First(c => c.Fact.Accession == accession).Transition
                : null;
            if (transition != false)
            {
                transitions[period.Key] = transition is null;
            }
        }

        return
        [
            .. candidates.Select(c => transitions.TryGetValue((c.Fact.Start!.Value, c.Fact.End), out bool ambiguous)
                ? c with { Annual = ambiguous && c.Annual, Transition = true }
                : c),
        ];
    }

    private static bool IsTransitionReport(Fact fact) => fact.Form.StartsWith("10-KT", StringComparison.Ordinal);

    private static bool IsAnnual(Fact fact) =>
        // A transition report (10-KT, 10-KT/A) covers a period that is not a fiscal year, whatever its length.
        fact.Form is "10-K" or "10-K/A"
        && fact.FiscalPeriod == "FY"
        && fact.End.DayNumber - fact.Start!.Value.DayNumber is >= MinYearDays and <= MaxYearDays;

    // One year per annual period end, earliest end first, with the facts that decide it (null when ambiguous). A value
    // the metric cannot hold is malformed data, not a missing year: it fails the read rather than let another year decide.
    private static List<Year> Years(List<Candidate> candidates, Submissions filings)
    {
        List<Year> years = [];
        foreach (IGrouping<DateOnly, Candidate> reports in candidates.Where(c => c.Annual).GroupBy(c => c.Fact.End).OrderBy(g => g.Key))
        {
            DateOnly[] starts = [.. reports.Select(c => c.Fact.Start!.Value).Distinct()];
            // A period that may have been a transition (its first reports' order unknown) is a year that decides nothing.
            Chosen? chosen = reports.Any(c => c.Transition) ? null : Choose(reports, filings);
            years.Add(new Year(starts.Min(), reports.Key, starts.Length == 1, chosen));
        }

        return years;
    }

    // The facts of the first filing at its top concept, or null when the first filing is unknown or those facts disagree.
    private static Chosen? Choose(IGrouping<DateOnly, Candidate> reports, Submissions filings)
    {
        if (FirstFiling(reports, filings) is not { } accession)
        {
            return null;
        }

        List<Candidate> filing = [.. reports.Where(c => c.Fact.Accession == accession)];
        int top = filing.Min(c => c.Priority);
        List<Candidate> best = [.. filing.Where(c => c.Priority == top)];
        if (best.Select(c => c.Fact.Value).Distinct().Count() != 1)
        {
            return null;
        }

        Candidate decides = best[0];
        return MetricValue.TryFromDecimal(decides.Fact.Value, out MetricValue value)
            ? new Chosen(decides.Fact, decides.Concept, value)
            : throw new MarketDataException($"EDGAR's us-gaap:{decides.Concept} for the fiscal year ended {reports.Key:yyyy-MM-dd} ({decides.Fact.Accession}) is outside the range a metric holds.");
    }

    // The accession of the filing that reported the year first, or null when the order is unknown: filing dates first,
    // then, among filings of the earliest date, acceptance times, which must all be listed and differ.
    private static string? FirstFiling(IEnumerable<Candidate> reports, Submissions filings)
    {
        DateOnly earliest = reports.Min(c => c.Fact.Filed);
        string[] accessions = [.. reports.Where(c => c.Fact.Filed == earliest).Select(c => c.Fact.Accession).Distinct(StringComparer.Ordinal)];
        if (accessions.Length == 1)
        {
            return accessions[0];
        }

        List<(string Accession, DateTimeOffset Accepted)> accepted = [];
        foreach (string accession in accessions)
        {
            if (!filings.Accepted.TryGetValue(accession, out DateTimeOffset at))
            {
                return null;
            }

            accepted.Add((accession, at));
        }

        accepted.Sort((a, b) => a.Accepted.CompareTo(b.Accepted));
        return accepted[0].Accepted < accepted[1].Accepted ? accepted[0].Accession : null;
    }

    // The non-annual periods from annual and transition reports: candidates for transition periods.
    private static List<Stretch> Stretches(List<Candidate> candidates, List<Year> years)
    {
        HashSet<(DateOnly, DateOnly)> annual = [.. years.Select(y => (y.Start, y.End))];
        return [.. candidates
            .Where(c => !c.Annual && !annual.Contains((c.Fact.Start!.Value, c.Fact.End)))
            .Select(c => new Stretch(c.Fact.Start!.Value, c.Fact.End, c.Transition))];
    }

    // Walks the chain from the deciding year past contiguous years to where it stops; see the class remarks.
    private static DateTimeOffset Chain(List<Year> years, int deciding, List<Stretch> shortPeriods)
    {
        for (int at = deciding; ; at++)
        {
            Year current = years[at];
            DateOnly nextDay = current.End.AddDays(1);
            DateOnly limit = current.End.AddDays(1 + MinYearDays);
            Year? following = at + 1 < years.Count ? years[at + 1] : null;
            Stretch[] adjacent = [.. shortPeriods.Where(s => s.Start == nextDay)];
            if (following is { OneStart: true } && following.Start == nextDay)
            {
                continue;
            }

            if (adjacent.Length > 0)
            {
                return EndOfDayBefore(Min(limit, adjacent.Min(s => s.End)));
            }

            if (following is null)
            {
                return EndOfDayBefore(limit);
            }

            return following.OneStart && following.Start > nextDay
                ? EndOfDayBefore(Min(limit, following.Start.AddDays(-1)))
                : EndOfDayBefore(nextDay);
        }
    }

    private static bool Overlap(Year a, Year b) => a.Start <= b.End && b.Start <= a.End;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static DateTimeOffset EndOfDayBefore(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddTicks(-1);

    // A reported fact, the priority of its concept (0 first), whether it is an annual period, and whether its period is
    // a transition period (from a transition report, or first reported on one).
    private sealed record Candidate(Fact Fact, int Priority, string Concept, bool Annual, bool Transition);

    // The facts that decide a year.
    private sealed record Chosen(Fact Fact, string Concept, MetricValue Value);

    // An annual period: its earliest reported start, whether all reports agree on it, and what decides it (null when ambiguous).
    private sealed record Year(DateOnly Start, DateOnly End, bool OneStart, Chosen? Chosen);

    // A non-annual period from an annual or transition report.
    private sealed record Stretch(DateOnly Start, DateOnly End, bool TransitionReport);
}
