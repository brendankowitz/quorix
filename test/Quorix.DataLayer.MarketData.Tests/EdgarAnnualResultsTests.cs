// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Units;
using Quorix.Markets;
using Quorix.Scoring.Reputation;
using static Quorix.DataLayer.MarketData.SecEdgarFundamentalsSource;

namespace Quorix.DataLayer.MarketData.Tests;

/// <summary>
/// The selection of the annual result that decides a fundamentals claim, case by case, led by the annual filings: which
/// period, which filing, how far the periods are known, and when the result was public. One rule throughout: a result is
/// official only when the filing history is unambiguous; otherwise the reading stays pending.
/// </summary>
public sealed class EdgarAnnualResultsTests
{
    private const string Unit = "USD";

    // Priority order: "Top" before "Low"; "Block" stops "Low" from counting.
    private static readonly Metric Wanted = new(Unit, ["Top", "Low"], ["Block"]);

    private static readonly Dictionary<string, SelectionCase> Selections = new(StringComparer.Ordinal)
    {
        ["one year"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24")],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["restated in a later 10-K: the first report decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 110, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["amended on a later day: the original decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a24A", "10-K/A", "2024-12-31", "2025-03-01")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["amended later without facts (a Part III amendment): the original decides"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24")],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a24A", "10-K/A", "2024-12-31", "2025-04-29")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["amended the same day under a higher-priority concept, accepted after the original"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), K("a24A", "10-K/A", "2024-12-31", "2025-02-20T16:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        // Changed in the filing-led design: settled on the amendment before.
        ["two filings the same day, the amendment accepted first: not an original report"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20T16:00:00Z"), K("a24A", "10-K/A", "2024-12-31", "2025-02-20T14:00:00Z")],
            "2025-03-31",
            Pending),

        // Changed: pending before. A list that reaches back to the period names every filing of it, so facts carrying an
        // accession it does not name are not read.
        ["facts of a filing the submissions list does not name are not read"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["two filings accepted at the same time: order unknown"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 90, "a24A"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), K("a24A", "10-K/A", "2024-12-31", "2025-02-20T14:00:00Z")],
            "2025-03-31",
            Pending),

        ["one filing, two concepts: the higher priority decides"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["one filing whose top concept disagrees with itself"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-01", "2024-12-31", 101, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept with no blocker in the filing decides"] = new(
            [Fy("Low", "2024-01-01", "2024-12-31", 90, "a24")],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24", knownBefore: "2025-12-16")),

        ["a fallback concept beside a blocker in the filing: not settled"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2024-01-01", "2024-12-31", 5, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside a blocker for one quarter inside the year: not settled"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2024-07-01", "2024-09-30", 2, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside a blocker only in a comparative year decides"] = new(
            [
                Fy("Low", "2023-01-01", "2023-12-31", 80, "a24"),
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2023-01-01", "2023-12-31", 5, "a24"),
                Fy("Block", "2023-10-01", "2023-12-31", 2, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24", knownBefore: "2025-12-16")),

        ["a blocker's year straddling the deciding year's start overlaps it: not settled"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Block", "2023-07-01", "2024-06-30", 5, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside a blocker for a quarter straddling the year's start: not settled"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2023-12-01", "2024-02-29", 2, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside the top concept for a quarter straddling the year's end: not settled"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Top", "2024-12-01", "2025-02-28", 30, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside a blocker starting on the year's last day: not settled"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2024-12-31", "2025-01-30", 2, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside a blocker starting the day after the year ends decides"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2025-01-01", "2025-01-31", 2, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24", knownBefore: "2025-12-16")),

        ["a fallback concept beside a blocker ending the day before the year starts decides"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2023-12-01", "2023-12-31", 2, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24", knownBefore: "2025-12-16")),

        ["a fallback concept beside the top concept for one quarter inside the year: not settled"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Top", "2024-10-01", "2024-12-31", 30, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        ["a fallback concept beside the top concept only for a comparative year decides"] = new(
            [
                Fy("Top", "2023-01-01", "2023-12-31", 85, "a24"),
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24", knownBefore: "2025-12-16")),

        ["the deciding year overlaps a comparative year under another concept of the metric"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 80, "a25"),
                Fy("Top", "2024-07-01", "2025-06-30", 200, "a25"),
            ],
            [K("a25", "10-K", "2025-06-30", "2025-08-20")],
            "2025-09-30",
            Pending,
            Earliest: "2025-03-01"),

        ["the top concept beside a blocker decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Block", "2024-01-01", "2024-12-31", 5, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["a blocker in another filing does not stop the fallback"] = new(
            [
                Fy("Low", "2024-01-01", "2024-12-31", 90, "a24"),
                Fy("Block", "2024-01-01", "2024-12-31", 5, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 90, "a24", knownBefore: "2025-12-31")),

        // Changed: pending before. Only the original's facts are read.
        ["a later report disagrees on the year's start"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-02", "2024-12-31", 100, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["the original reports the year under another concept; a later 10-K first uses a supported one: not settled"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2025-03-31",
            Pending),

        ["years listed out of order"] = new(
            [
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2023-01-01", "2023-12-31", 50, "a23"),
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
            ],
            [K("a25", "10-K", "2025-12-31", "2026-02-20"), K("a23", "10-K", "2023-12-31", "2024-02-20"), K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-06-30",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["a missing year: not settled after it could have ended"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2026-01-01", "2026-12-31", 300, "a26"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a26", "10-K", "2026-12-31", "2027-02-20")],
            "2026-03-31",
            Pending),

        ["a missing year: settled before it could have ended"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2026-01-01", "2026-12-31", 300, "a26"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a26", "10-K", "2026-12-31", "2027-02-20")],
            "2025-06-30",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16")),

        ["an unreported stretch shorter than a year: not settled after it could have ended"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-04-01", "2026-03-31", 300, "a26"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a26", "10-K", "2026-03-31", "2026-05-20")],
            "2025-06-30",
            Pending),

        ["an unreported stretch: settled before the earliest day it could have ended"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-04-01", "2026-03-31", 300, "a26"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a26", "10-K", "2026-03-31", "2026-05-20")],
            "2025-03-15",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-03-16")),

        ["52/53-week years follow one another with no tolerance"] = new(
            [
                Fy("Top", "2022-01-02", "2022-12-31", 80, "a22"),
                Fy("Top", "2023-01-01", "2023-12-30", 90, "a23"),
                Fy("Top", "2023-12-31", "2025-01-04", 100, "a24"),
            ],
            [K("a22", "10-K", "2022-12-31", "2023-02-20"), K("a23", "10-K", "2023-12-30", "2024-02-20"), K("a24", "10-K", "2025-01-04", "2025-02-20")],
            "2024-12-31",
            Decides("2023-12-30", 90, "a23", knownBefore: "2025-01-04")),

        ["the next period of report a year's length later bounds the deciding one"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2026-01-15", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2026-01-15", "2026-03-01")],
            "2025-12-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2026-01-15")),

        ["a next period of report more than a year's length later: a stretch went unreported"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2026-01-16", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2026-01-16", "2026-03-01")],
            "2025-12-31",
            Pending),

        ["a 348-day period is not a year"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-15", 100, "a24"),
                Fy("Top", "2024-12-16", "2025-11-30", 200, "a25"),
                Fy("Top", "2025-12-01", "2026-11-14", 300, "a26"),
            ],
            [K("a24", "10-K", "2024-12-15", "2025-02-20"), K("a25", "10-K", "2025-11-30", "2026-02-20"), K("a26", "10-K", "2026-11-14", "2027-02-20")],
            "2026-11-30",
            Pending),

        ["a 349-day period is a year"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-15", 100, "a24"),
                Fy("Top", "2024-12-16", "2025-11-30", 200, "a25"),
                Fy("Top", "2025-12-01", "2026-11-14", 300, "a26"),
            ],
            [K("a24", "10-K", "2024-12-15", "2025-02-20"), K("a25", "10-K", "2025-11-30", "2026-02-20"), K("a26", "10-K", "2026-11-14", "2027-02-20")],
            "2026-11-13",
            Decides("2025-11-30", 200, "a25", knownBefore: "2026-11-14")),

        ["a claim in the last weeks before the next year could end: pending until the next annual filing is listed"] = new(
            [Fy("Top", "2025-01-01", "2025-12-31", 200, "a25")],
            [K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2026-12-20",
            Pending),

        ["a claim in the last weeks before the next year ends, once that year's filing is listed"] = new(
            [Fy("Top", "2025-01-01", "2025-12-31", 200, "a25")],
            [K("a25", "10-K", "2025-12-31", "2026-02-20"), K("a26", "10-K", "2026-12-31", "2027-02-20")],
            "2026-12-20",
            Decides("2025-12-31", 200, "a25", knownBefore: "2026-12-31")),

        ["a transition report after the deciding year: the transition period is the claim's and decides nothing"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-09-30",
            Pending),

        ["a transition report after a gap: the year decides before the transition period ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-02", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-03-31",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a transition report overlapping the deciding year: the transition period is the claim's"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2026-12-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-09-30",
            Pending),

        ["a transition report after later consecutive years bounds only what follows it"] = new(
            [
                Fy("Top", "2025-01-01", "2025-12-31", 90, "a25"),
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a25", "10-K", "2025-12-31", "2026-02-20"), K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2026-09-30",
            Decides("2025-12-31", 90, "a25", knownBefore: "2026-12-31")),

        ["a transition period filed on a 10-K: its original report has no year"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-K", "2027-06-30", "2027-08-20")],
            "2027-09-30",
            Pending),

        ["a transition period repeated as a fiscal year in a later 10-K stays a transition"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-12-25", 150, "t27"),
                Fy("Top", "2027-01-01", "2027-12-25", 150, "a28"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-12-25", "2028-02-20"), K("a28", "10-K", "2028-12-30", "2029-02-20")],
            "2028-03-31",
            Pending),

        ["a fiscal year repeated in a later transition report stays a year"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2026-01-01", "2026-12-31", 100, "t27"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-03-31",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["two periods in a transition report: the transition period is the claim's"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
                Fy("Top", "2027-01-01", "2027-03-31", 20, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-09-30",
            Pending),

        ["a transition report beside a later full year: the year before decides before the transition period ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-12-31", 200, "a27"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("a27", "10-K", "2027-12-31", "2028-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-03-31",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a quarter of the next year in its 10-K is not a period of report"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-03-31", 40, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        // A transition period presented as a 12-month year on Form 10-K: it starts before the last period of report.
        ["the deciding year overlaps an earlier period of report"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-07-01", "2025-06-30", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-06-30", "2025-08-20")],
            "2025-09-30",
            Pending),

        ["the deciding year overlaps a comparative year in its own filing, the earlier filing older than the list"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a25"),
                Fy("Top", "2024-07-01", "2025-06-30", 200, "a25"),
            ],
            [K("a25", "10-K", "2025-06-30", "2025-08-20")],
            "2025-09-30",
            Pending,
            Earliest: "2025-03-01"),

        ["the deciding year starts on the last day of the period of report before it"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-12-31", "2025-12-30", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-30", "2026-02-20")],
            "2026-03-31",
            Pending),

        ["a 10-K with its comparative years decides"] = new(
            [
                Fy("Top", "2023-01-01", "2023-12-31", 80, "a25"),
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
            ],
            [K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2026-03-31",
            Decides("2025-12-31", 200, "a25", knownBefore: "2026-12-16"),
            Earliest: "2025-03-01"),

        ["one filing whose facts agree on the value but not the year's start"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-01-02", "2024-12-31", 100, "a24"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending),

        // A December year end moving to June: a 10-KT for January to June that also reports the quarter to March.
        ["a 10-KT reporting periods ending March and June: an April claim is decided by the year before"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-03-31", 20, "t27"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-04-15",
            Decides("2026-12-31", 100, "a26", knownBefore: "2027-06-30")),

        ["a 10-KT reporting periods ending March and June: a July claim falls in the transition period and is not settled"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-03-31", 20, "t27"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20")],
            "2027-07-15",
            Pending),

        ["a 10-KT for a transition period ending in March: an April claim falls in it and is not settled"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-03-31", 20, "t27"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-03-31", "2027-05-20")],
            "2027-04-15",
            Pending),

        ["the first full year after a transition period decides once it ends"] = new(
            [
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a26"),
                Fy("Top", "2027-01-01", "2027-06-30", 50, "t27"),
                Fy("Top", "2026-01-01", "2026-12-31", 100, "a28"),
                Fy("Top", "2027-07-01", "2028-06-30", 120, "a28"),
            ],
            [K("a26", "10-K", "2026-12-31", "2027-02-20"), K("t27", "10-KT", "2027-06-30", "2027-08-20"), K("a28", "10-K", "2028-06-30", "2028-08-20")],
            "2028-07-15",
            Decides("2028-06-30", 120, "a28", knownBefore: "2029-06-15")),

        // Changed: pending before. No period of report ends between the two.
        ["the deciding year overlaps a later one"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2024-07-01", "2025-06-30", 200, "a25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-06-30", "2025-08-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-06-30")),

        ["a later period whose filing order is unknown still bounds the deciding one"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 210, "a25A"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20T14:00:00Z"), K("a25A", "10-K/A", "2025-12-31", "2026-02-20T14:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["no period of report by the deadline"] = new(
            [Fy("Top", "2025-01-01", "2025-12-31", 200, "a25")],
            [K("a25", "10-K", "2025-12-31", "2026-02-20")],
            "2024-12-31",
            Pending),

        ["quarterly reports only"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "q")],
            [],
            "2025-03-31",
            Pending),

        ["a 10-K and a 10-KT of one period filed the same day, the 10-K accepted first: a year that decides"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20T14:00:00Z"), K("t25", "10-KT", "2025-12-31", "2026-02-20T16:00:00Z")],
            "2026-03-31",
            Decides("2025-12-31", 200, "a25", knownBefore: "2026-12-16")),

        ["a 10-K and a 10-KT of one period filed the same day, the 10-K accepted first: the year before decides before it"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20T14:00:00Z"), K("t25", "10-KT", "2025-12-31", "2026-02-20T16:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["a 10-K and a 10-KT of one period filed the same day, the 10-KT accepted first: a transition, not a year"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20T16:00:00Z"), K("t25", "10-KT", "2025-12-31", "2026-02-20T14:00:00Z")],
            "2026-03-31",
            Pending),

        ["a 10-K and a 10-KT of one period accepted at the same time: the period decides nothing"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20T14:00:00Z"), K("t25", "10-KT", "2025-12-31", "2026-02-20T14:00:00Z")],
            "2026-03-31",
            Pending),

        ["a 10-K and a 10-KT of one period accepted at the same time: the year before decides before it"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "a25"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("a25", "10-K", "2025-12-31", "2026-02-20T14:00:00Z"), K("t25", "10-KT", "2025-12-31", "2026-02-20T14:00:00Z")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-31")),

        ["a year from a transition report alone is not a year"] = new(
            [
                Fy("Top", "2024-01-01", "2024-12-31", 100, "a24"),
                Fy("Top", "2025-01-01", "2025-12-31", 200, "t25"),
            ],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("t25", "10-KT", "2025-12-31", "2026-02-20")],
            "2026-03-31",
            Pending),

        ["an annual filing without a period of report filed after the period: not settled"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24")],
            [K("a24", "10-K", "2024-12-31", "2025-02-20"), K("x25", "10-K", null, "2025-03-01")],
            "2025-03-31",
            Pending),

        ["a submissions list that starts after the period of report: not settled"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24")],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Pending,
            Earliest: "2025-01-01"),

        ["a submissions list that starts on the period of report reaches every filing of it"] = new(
            [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24")],
            [K("a24", "10-K", "2024-12-31", "2025-02-20")],
            "2025-03-31",
            Decides("2024-12-31", 100, "a24", knownBefore: "2025-12-16"),
            Earliest: "2024-12-31"),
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

    private static readonly DateTimeOffset TenKAccepted = At("2025-02-20T14:00:00Z");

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
        Submissions filings = new(Day(given.Earliest ?? "2020-01-01"), given.Filings, []);

        // Act
        FundamentalsReading reading = EdgarAnnualResults.Read(facts, Wanted, filings, Day(given.Deadline));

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

    // The leaderboard counts two claims one filing can decide as one result. Were its bound shorter, one filing could count twice.
    [Fact]
    public void GivenAnyNextFiscalYearEnd_WhenOneFilingDecides_ThenItsFurthestDeadlinesAreWithinTheLeaderboardsBound()
    {
        // Arrange
        DateOnly period = Day("2024-12-31");
        CompanyFacts facts = new(new Dictionary<(string, string), IReadOnlyList<Fact>> { [("Top", Unit)] = [Fy("Top", "2024-01-01", "2024-12-31", 100, "a24").Fact] });
        bool Decides(int? next, int days)
        {
            AnnualFiling[] later = next is { } gap ? [K("a25", "10-K", period.AddDays(gap).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "2026-09-01")] : [];
            Submissions filings = new(Day("2020-01-01"), [K("a24", "10-K", "2024-12-31", "2025-02-20"), .. later], []);
            return EdgarAnnualResults.Read(facts, Wanted, filings, period.AddDays(days)).Point?.FiscalYearEnd == period;
        }

        // Act: the first deadline a filing can decide is its year's end.
        int furthest = Enumerable.Range(300, 200).Select(gap => (int?)gap).Append(null)
            .Max(next => Enumerable.Range(0, 600).Last(days => Decides(next, days)));

        // Assert
        furthest.ShouldBe(PeerScores.SharedFilingDays - 1);
    }

    [Theory]
    [MemberData(nameof(PublicTimeNames))]
    public void GivenResultsAnnouncements_WhenTheYearsPublicTimeIsTaken_ThenItIsTheEarliestKnownOrTheYearsEnd(string name)
    {
        // Arrange: FY2024, whose 10-K was accepted on 20 February 2025.
        PublicCase given = PublicTimes[name];
        Submissions filings = new(
            new DateOnly(2024, 1, 1),
            [],
            [.. given.Announcements.Select(a => new Announcement(At(a.Accepted), a.ReportDate is null ? null : StartOfEasternDay(Day(a.ReportDate))))]);

        // Act
        DateTimeOffset? publicAt = filings.PublicAt(new DateOnly(2024, 12, 31), TenKAccepted);

        // Assert
        publicAt.ShouldBe(given.PublicAt is null ? null : At(given.PublicAt));
    }

    [Theory]
    [InlineData("2025-01-01", false)]
    [InlineData("2024-12-31", true)]
    public void GivenASubmissionsListThatMayMissFilings_WhenThePublicTimeIsTaken_ThenItIsUnknown(string earliest, bool known)
    {
        // Arrange: a list that starts after the year ended may miss an announcement.
        Submissions filings = new(Day(earliest), [], []);

        // Act
        DateTimeOffset? publicAt = filings.PublicAt(new DateOnly(2024, 12, 31), TenKAccepted);

        // Assert
        (publicAt is not null).ShouldBe(known);
    }

    private static (string Concept, Fact Fact) Fy(string concept, string start, string end, decimal value, string accession) =>
        (concept, new Fact(Day(start), Day(end), value, accession));

    // An annual filing; an acceptance given as a day is taken at 14:00 UTC that day.
    private static AnnualFiling K(string accession, string form, string? reportDate, string accepted)
    {
        DateTimeOffset at = At(accepted.Length == 10 ? accepted + "T14:00:00Z" : accepted);
        return new AnnualFiling(accession, form, reportDate is null ? null : Day(reportDate), DateOnly.FromDateTime(at.UtcDateTime), at);
    }

    private static Expected Decides(string year, decimal value, string accession, string knownBefore) => new(year, value, accession, knownBefore);

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    /// <param name="Year">The deciding year's end, or null when the reading is pending.</param>
    /// <param name="Value">The deciding value.</param>
    /// <param name="Accession">The filing whose facts decide.</param>
    /// <param name="KnownBefore">The watermark is the end of the day before this day.</param>
    private sealed record Expected(string? Year, decimal Value, string? Accession, string? KnownBefore);

    /// <param name="Facts">The company's facts.</param>
    /// <param name="Filings">The annual filings on its submissions list.</param>
    /// <param name="Deadline">The claim's date.</param>
    /// <param name="Expected">The reading.</param>
    /// <param name="Earliest">The filing date of the oldest filing listed (default 2020-01-01).</param>
    private sealed record SelectionCase((string Concept, Fact Fact)[] Facts, AnnualFiling[] Filings, string Deadline, Expected Expected, string? Earliest = null);

    private sealed record PublicCase((string Accepted, string? ReportDate)[] Announcements, string? PublicAt);
}
