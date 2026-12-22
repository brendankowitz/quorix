// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;
using Quorix.Markets;
using static Quorix.DataLayer.MarketData.SecEdgarFundamentalsSource;

namespace Quorix.DataLayer.MarketData.Tests;

/// <summary>
/// The selection of the annual result that decides a fundamentals claim, case by case: which year, which filing, how
/// far the years are known, and when the result was public. One rule throughout: a result is official only when the
/// filing history is unambiguous; otherwise the reading stays pending.
/// </summary>
public sealed class EdgarAnnualResultsTests
{
    private const string Unit = "USD";

    // Priority order: "Top" before "Low".
    private static readonly string[] Concepts = ["Top", "Low"];

    private static readonly Dictionary<string, SelectionCase> Selections = new(StringComparer.Ordinal)
    {
        ["one year"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20")],
            [],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["restated in a later 10-K: the first report decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 110, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
            ],
            [],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-12-16")),

        ["amended on a later day: the original decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A", "10-K/A", "2025-03-01"),
            ],
            [],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["amended the same day under a higher-priority concept, accepted after the original"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A", "10-K/A", "2025-02-20"),
            ],
            [("a24", "2025-02-20T14:00:00Z"), ("a24A", "2025-02-20T16:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["two filings the same day: the one accepted first decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A", "10-K/A", "2025-02-20"),
            ],
            [("a24", "2025-02-20T16:00:00Z"), ("a24A", "2025-02-20T14:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24A", knownBefore: "2025-12-16")),

        ["two filings the same day, one not on the submissions list: order unknown"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A", "10-K/A", "2025-02-20"),
            ],
            [("a24", "2025-02-20T14:00:00Z")],
            "2025-03-31",
            Pending),

        ["two filings accepted at the same time: order unknown"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A", "10-K/A", "2025-02-20"),
            ],
            [("a24", "2025-02-20T14:00:00Z"), ("a24A", "2025-02-20T14:00:00Z")],
            "2025-03-31",
            Pending),

        ["one filing, two concepts: the higher priority decides"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
            ],
            [],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["one filing whose top concept disagrees with itself"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 101, "a24", "10-K", "2025-02-20"),
            ],
            [],
            "2025-03-31",
            Pending),

        ["reports disagree on the year's start"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-01-02", "2024-12-31", 100, "a25", "10-K", "2026-02-20"),
            ],
            [],
            "2025-03-31",
            Pending),

        ["years listed out of order"] = new(
            [
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2023-01-01", "2023-12-31", 50, "a23", "10-K", "2024-02-20"),
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
            ],
            [],
            "2025-06-30",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-12-16")),

        ["a missing year: known only to before it could end"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2026-01-01", "2026-12-31", 300, "a26", "10-K", "2027-02-20"),
            ],
            [],
            "2026-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["an unreported stretch shorter than a year: known only to before it ends"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-04-01", "2026-03-31", 300, "a26", "10-K", "2026-05-20"),
            ],
            [],
            "2025-06-30",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-03-31")),

        ["52/53-week years follow one another with no tolerance"] = new(
            [
                Fy("Top", "2022-01-02", "2022-12-31", 80, "a22", "10-K", "2023-02-20"),
                Fy("Top", "2023-01-01", "2023-12-30", 90, "a23", "10-K", "2024-02-20"),
                Fy("Top", "2023-12-31", "2025-01-04", 100, "a24", "10-K", "2025-02-20"),
            ],
            [],
            "2024-12-31",
            Decides("2023-12-30", 90, "a23", knownBefore: "2025-12-20")),

        ["a 379-day year right after the deciding one continues the chain"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2026-01-15", 200, "a25", "10-K", "2026-03-01"),
            ],
            [],
            "2025-12-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-12-31")),

        ["a 380-day period is not a year: the chain stops before the next could end"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2026-01-16", 200, "a25", "10-K", "2026-03-01"),
            ],
            [],
            "2025-12-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["a 349-day year is a year; 348 days is not"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-15", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-12-16", "2025-11-30", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-12-01", "2026-11-14", 300, "a26", "10-K", "2027-02-20"),
            ],
            [],
            "2026-11-30",
            Decides("2025-11-30", 200, "a25", knownBefore: "2026-11-14")),

        ["a transition report after the deciding year: known only to before it ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2027-09-30",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a transition report after a gap from the deciding year: known only to before it ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-02", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2027-09-30",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a transition report overlapping the deciding year: known only to before it ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2026-12-01", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2027-09-30",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a transition report after later contiguous years bounds only what follows it"] = new(
            [
                Fy("Top", "2025-01-01", "2025-12-31", 90, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2026-09-30",
            Decides("2025-12-31", 90, "a25", knownBefore: "2027-06-30")),

        ["a transition period filed on a 10-K: known only to before it ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27", "10-K", "2027-08-20"),
            ],
            [],
            "2027-09-30",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a transition period repeated as a fiscal year in a later 10-K stays a transition"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-01", "2027-12-25", 150, "t27", "10-KT", "2028-02-20"),
                Fy("Top", "2027-01-01", "2027-12-25", 150, "a28", "10-K", "2029-02-20"),
            ],
            [],
            "2028-03-31",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-12-16")),

        ["a fiscal year repeated in a later transition report stays a year"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2026-01-01", "2026-12-31", 100, "t27", "10-KT", "2027-08-20"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2027-03-31",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["two periods after the deciding year from the same start: known only to before the earlier ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
                Fy("Top", "2027-01-01", "2027-03-31", 20, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2027-09-30",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-03-31")),

        ["a transition report beside a full year starting the same day: known only to before it ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26", "10-K", "2027-02-20"),
                Fy("Top", "2027-01-01", "2027-12-31", 200, "a27", "10-K", "2028-02-20"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27", "10-KT", "2027-08-20"),
            ],
            [],
            "2027-03-31",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a quarter of the next year in its 10-K is not a transition"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-03-31", 40, "a25", "10-K", "2026-02-20"),
            ],
            [],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-12-16")),

        ["the deciding year overlaps an earlier one"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-07-01", "2025-06-30", 200, "a25", "10-K", "2025-08-20"),
            ],
            [],
            "2025-09-30",
            Pending),

        ["the deciding year overlaps a later one"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2024-07-01", "2025-06-30", 200, "a25", "10-K", "2025-08-20"),
            ],
            [],
            "2025-03-31",
            Pending),

        ["a later year whose filing order is unknown still continues the chain"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 210, "a25A", "10-K/A", "2026-02-20"),
            ],
            [],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-12-16")),

        ["no year ends by the deadline"] = new(
            [Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20")],
            [],
            "2024-12-31",
            Pending),

        ["quarterly reports only"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "q", "10-Q", "2025-02-20")],
            [],
            "2025-03-31",
            Pending),

        ["a 10-K and a 10-KT of one period filed the same day, the 10-K accepted first: a year that decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25", "10-KT", "2026-02-20"),
            ],
            [("a25", "2026-02-20T14:00:00Z"), ("t25", "2026-02-20T16:00:00Z")],
            "2026-03-31",
            Decides("2025-12-31", 200, "a25", knownBefore: "2026-12-16")),

        ["a 10-K and a 10-KT of one period filed the same day, the 10-K accepted first: no transition bound before it"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25", "10-KT", "2026-02-20"),
            ],
            [("a25", "2026-02-20T14:00:00Z"), ("t25", "2026-02-20T16:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-12-16")),

        ["a 10-K and a 10-KT of one period filed the same day, the 10-KT accepted first: a transition, not a year"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25", "10-KT", "2026-02-20"),
            ],
            [("t25", "2026-02-20T14:00:00Z"), ("a25", "2026-02-20T16:00:00Z")],
            "2026-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["a 10-K and a 10-KT of one period filed the same day in an unknown order: the period decides nothing"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25", "10-KT", "2026-02-20"),
            ],
            [("a25", "2026-02-20T14:00:00Z")],
            "2026-03-31",
            Pending),

        ["a 10-K and a 10-KT of one period accepted at the same time: the year before is known only to before it ends"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25", "10-K", "2026-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25", "10-KT", "2026-02-20"),
            ],
            [("a25", "2026-02-20T14:00:00Z"), ("t25", "2026-02-20T14:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["a year from a transition report alone is not a year"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24", "10-K", "2025-02-20"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25", "10-KT", "2026-02-20"),
            ],
            [],
            "2026-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),
    };

    private static readonly Dictionary<string, PublicCase> PublicTimes = new(StringComparer.Ordinal)
    {
        ["the 10-K alone"] = new([], "2025-02-20T14:00:00Z"),

        ["announcements accepted out of report-date order: the earliest report date"] = new(
            [("2025-02-12T21:00:00Z", "2025-02-10"), ("2025-02-11T12:00:00Z", "2025-02-11")],
            "2025-02-10T05:00:00Z"),

        ["an announcement accepted before its report date's day starts counts from its acceptance"] = new(
            [("2025-02-11T03:00:00Z", "2025-02-11")],
            "2025-02-11T03:00:00Z"),

        ["an announcement before the 10-K without a report date: public from the year's end"] = new(
            [("2025-02-11T12:00:00Z", "2025-02-11"), ("2025-02-12T12:00:00Z", null)],
            null),

        ["an announcement after the 10-K without a report date is not counted"] = new(
            [("2025-02-11T12:00:00Z", "2025-02-11"), ("2025-04-25T12:00:00Z", null)],
            "2025-02-11T05:00:00Z"),

        ["an announcement furnished after the 10-K counts from its earlier report date"] = new(
            [("2025-02-25T12:00:00Z", "2025-02-05")],
            "2025-02-05T05:00:00Z"),

        ["a report date before the year ended counts from the year's end"] = new(
            [("2025-01-10T12:00:00Z", "2024-11-30")],
            "2024-12-31T00:00:00Z"),

        ["an announcement accepted on or before the year's last day is not this year's"] = new(
            [("2024-12-31T12:00:00Z", "2024-12-31")],
            "2025-02-20T14:00:00Z"),
    };

    public static TheoryData<string> SelectionNames => [.. Selections.Keys];

    public static TheoryData<string> PublicTimeNames => [.. PublicTimes.Keys];

    private static Expected Pending => new(null, 0, null, null);

    [Theory]
    [MemberData(nameof(SelectionNames))]
    public void GivenAFilingHistory_WhenTheAnnualResultIsSelected_ThenOnlyAnUnambiguousHistoryDecides(string name)
    {
        // Arrange
        SelectionCase given = Selections[name];
        CompanyFacts facts = new(given.Facts.GroupBy(f => f.Concept).ToDictionary(g => (g.Key, Unit), g => (IReadOnlyList<Fact>)[.. g.Select(f => f.Fact)]));
        Submissions filings = new(
            new DateOnly(2020, 1, 1),
            given.Accepted.ToDictionary(a => a.Accession, a => DateTimeOffset.Parse(a.At, System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal),
            []);

        // Act
        FundamentalsReading reading = EdgarAnnualResults.Read(facts, Unit, Concepts, filings, Day(given.Deadline));

        // Assert
        Expected expected = given.Expected;
        if (expected.Year is null)
        {
            reading.Point.ShouldBeNull();
            reading.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
            return;
        }

        FundamentalsPoint point = reading.Point.ShouldNotBeNull();
        point.FiscalYearEnd.ShouldBe(Day(expected.Year));
        point.Value.ShouldBe(MetricValue.FromDecimal(expected.Value));
        point.Reference!.ShouldStartWith($"EDGAR {expected.Accession} ");
        reading.CompleteThrough.ShouldBe(new DateTimeOffset(Day(expected.KnownBefore!).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddTicks(-1));
    }

    [Theory]
    [MemberData(nameof(PublicTimeNames))]
    public void GivenResultsAnnouncements_WhenTheYearsPublicTimeIsTaken_ThenItIsTheEarliestKnownOrTheYearsEnd(string name)
    {
        // Arrange: FY2024, whose 10-K was accepted on 20 February 2025.
        PublicCase given = PublicTimes[name];
        Submissions filings = new(
            new DateOnly(2024, 1, 1),
            new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal) { ["a24"] = DateTimeOffset.Parse("2025-02-20T14:00:00Z", System.Globalization.CultureInfo.InvariantCulture) },
            [.. given.Announcements.Select(a => new Announcement(
                DateTimeOffset.Parse(a.Accepted, System.Globalization.CultureInfo.InvariantCulture),
                a.ReportDate is null ? null : StartOfEasternDay(Day(a.ReportDate))))]);

        // Act
        DateTimeOffset? publicAt = filings.PublicAt(new DateOnly(2024, 12, 31), "a24");

        // Assert
        publicAt.ShouldBe(given.PublicAt is null ? null : DateTimeOffset.Parse(given.PublicAt, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("2025-01-01", "a24", false)]
    [InlineData("2024-01-01", "missing", false)]
    [InlineData("2024-01-01", "a24", true)]
    public void GivenASubmissionsListThatMayMissFilings_WhenThePublicTimeIsTaken_ThenItIsUnknown(string earliest, string accession, bool known)
    {
        // Arrange: a list that starts after the year ended, or does not name the 10-K, may miss an announcement.
        Submissions filings = new(
            Day(earliest),
            new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal) { ["a24"] = DateTimeOffset.Parse("2025-02-20T14:00:00Z", System.Globalization.CultureInfo.InvariantCulture) },
            []);

        // Act
        DateTimeOffset? publicAt = filings.PublicAt(new DateOnly(2024, 12, 31), accession);

        // Assert
        (publicAt is not null).ShouldBe(known);
    }

    private static (string Concept, Fact Fact) Fy(string concept, string start, string end, decimal value, string accession, string form, string filed) =>
        (concept, new Fact(Day(start), Day(end), value, accession, "FY", form, Day(filed)));

    private static Expected Decides(string year, decimal value, string accession, string knownBefore) => new(year, value, accession, knownBefore);

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <param name="Year">The deciding year's end, or null when the reading is pending.</param>
    /// <param name="Value">The deciding value.</param>
    /// <param name="Accession">The filing whose facts decide.</param>
    /// <param name="KnownBefore">The watermark is the end of the day before this day.</param>
    private sealed record Expected(string? Year, decimal Value, string? Accession, string? KnownBefore);

    private sealed record SelectionCase((string Concept, Fact Fact)[] Facts, (string Accession, string At)[] Accepted, string Deadline, Expected Expected);

    private sealed record PublicCase((string Accepted, string? ReportDate)[] Announcements, string? PublicAt);
}
