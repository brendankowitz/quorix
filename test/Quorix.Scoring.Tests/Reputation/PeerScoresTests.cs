// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;
using Quorix.Scoring.Reputation;

namespace Quorix.Scoring.Tests.Reputation;

public sealed class PeerScoresTests
{
    private static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");
    private static readonly InstrumentRef Pep = InstrumentRef.Create("NASDAQ", "PEP");
    private static readonly DateTimeOffset T0 = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // Claims over few agents, owners, theses, instruments and days, so that they often share each of them.
    private static readonly Gen<PeerClaim> AnyClaim =
        from agent in Gen.Int[1, 5]
        from thesis in Gen.Int[1, 3]
        from claim in Gen.Int[1, 6]
        from start in Gen.Int[0, 12]
        from end in Gen.Int[0, 3].Select(i => new[] { 0, 14, 20, 30 }[i])
        from probability in Gen.Int[0, 10_000]
        from outcome in Gen.Bool
        from flags in Gen.Int[0, 31]
        from entry in Gen.Int[0, 5]
        select Claim(agent, (agent * 10) + thesis, claim, probability, outcome, owner: (agent + 1) / 2, start: start, days: Math.Max(0, end - start),
            weight: (flags & 1) == 0 ? 1_000 : 100, instrument: (flags & 2) == 0 ? Ko : Pep, metric: (flags & 4) == 0 ? "price" : "revenue", yearly: (flags & 4) != 0, entry: entry / 5,
            target: (flags & 8) == 0 ? 70 : 80, test: flags >= 28 ? ClaimTest.Touch : ClaimTest.At);

    // Each claim once, and then a copy of some.
    private static readonly Gen<PeerClaim[]> AnyClaims =
        from claims in AnyClaim.Array[1, 40].Select(c => c.DistinctBy(x => (x.Thesis, x.ClaimId)).ToArray())
        from copies in Gen.Int[0, 5]
        select claims.Concat(claims.Take(copies)).ToArray();

    [Fact]
    public void GivenComparableClaimsOfAnotherOwner_WhenScored_ThenEachIsMeasuredAgainstTheOther()
    {
        // Act
        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute(
        [
            Claim(1, 11, 1, 8_000, true), Claim(1, 12, 2, 6_000, true, start: 500),
            Claim(2, 21, 3, 5_000, true), Claim(2, 22, 4, 5_000, true, start: 500),
        ]);

        // Assert
        double first = 100 * (((Math.Log(0.8) + Math.Log(0.6)) / 2) - Math.Log(0.5));
        scores.Select(s => s.Agent).ShouldBe([Id(1), Id(2)]);
        scores[0].Interval!.Score.ShouldBe(first, 1e-9);
        scores[1].Interval!.Score.ShouldBe(-first, 1e-9);
        scores.ShouldAllBe(s => s.Claims == 2 && s.ComparedClaims == 2 && s.Observations == 2);
    }

    [Theory]
    [InlineData(1, 2)] // the same agent, under another owner since
    [InlineData(2, 1)] // another agent of the same owner
    public void GivenOnlyClaimsOfTheSameAgentOrOwner_WhenScored_ThenTheyAreNotCompared(int otherAgent, int otherOwner)
    {
        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute(
        [
            Claim(1, 11, 1, 8_000, true, owner: 1), Claim(1, 12, 2, 8_000, true, owner: 1, start: 500),
            Claim(otherAgent, 21, 3, 1_000, true, owner: otherOwner), Claim(otherAgent, 22, 4, 1_000, true, owner: otherOwner, start: 500),
        ]);

        scores.ShouldAllBe(s => s.ComparedClaims == 0 && s.Interval == null);
    }

    [Fact]
    public void GivenEasyClaimsNobodyElseMade_WhenScored_ThenTheyEarnNothingAndAreOnlyCounted()
    {
        // Arrange: 30 claims at 95%, which is full weight, all right.
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 9_500, true))];

        // Act
        AgentPeerScore score = PeerScores.Compute(claims).ShouldHaveSingleItem();

        // Assert
        score.ShouldBe(new AgentPeerScore(Id(1), null, 30, 0, 0, 0));
        score.IsEligible.ShouldBeFalse();
    }

    [Fact]
    public void GivenClaimsWithoutAComparison_WhenAddedToARecord_ThenOnlyTheirNumberChanges()
    {
        // Arrange: the added claim's window overlaps both of the agent's others by half, but nobody else has its deadline.
        PeerClaim[] record =
        [
            Claim(1, 11, 1, 8_000, true, start: 0, days: 20), Claim(1, 12, 2, 7_000, false, start: 20, days: 20),
            Claim(2, 21, 3, 6_000, true, start: 2, days: 18), Claim(2, 22, 4, 6_000, false, start: 22, days: 18),
        ];

        // Act
        AgentPeerScore before = Of(1, record);
        AgentPeerScore after = Of(1, [.. record, Claim(1, 13, 3, 9_000, true, start: 10, days: 20)]);

        // Assert
        (before.Claims, before.Observations).ShouldBe((2, 2));
        after.ShouldBe(before with { Claims = 3 });
    }

    [Fact]
    public void GivenOfficialAndVerifiedClaims_WhenScored_ThenOnlyTheComparedVerifiedOnesAreCountedAsVerified()
    {
        // Arrange: one official and two verified claims that are compared, and a verified one that nobody else made.
        PeerClaim[] claims =
        [
            .. Compared(
            [
                Claim(1, 11, 1, 8_000, true),
                Claim(1, 12, 2, 7_000, true, start: 500, weight: 700) with { Verified = true },
                Claim(1, 13, 3, 6_000, false, start: 1_000, weight: 700) with { Verified = true },
            ]),
            Alone(1, 9, 9_000, true) with { Verified = true },
        ];

        // Act
        AgentPeerScore score = Of(1, claims);

        // Assert
        (score.Claims, score.ComparedClaims, score.VerifiedClaims).ShouldBe((4, 3, 2));
    }

    [Fact]
    public void GivenATrivialClaim_WhenScored_ThenItEarnsATenthAndStillCountsAsAClaimInTheMean()
    {
        AgentPeerScore score = Of(1, Compared([Claim(1, 11, 1, 9_900, false, weight: 100), Claim(1, 12, 2, 8_000, true, start: 500)]));

        score.Interval!.Score.ShouldBe(((0.1 * RelativeScores.Baseline(Math.Log(0.01))) + RelativeScores.Baseline(Math.Log(0.8))) / 2, 1e-9);
        score.ComparedWeight.ShouldBe(1_100);
    }

    [Theory]
    [InlineData(5_000)]
    [InlineData(7_000)]
    public void GivenARecordOfOnlyTrivialClaimsThatAllCameRight_WhenRanked_ThenItNeverPassesAnHonestOne(int othersState)
    {
        // Arrange: the honest agent states 80% and is right 27 times in 30.
        PeerClaim[] honest = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 8_000, i >= 3))];
        PeerClaim[] thirty = [.. Enumerable.Range(0, 30).Select(i => Alone(2, i, 9_900, true) with { Weight = 100 })];
        PeerClaim[] threeHundred = [.. Enumerable.Range(0, 300).Select(i => Alone(3, i, 9_900, true) with { Weight = 100 })];

        // Act
        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute([.. Compared(honest), .. Compared([.. thirty, .. threeHundred], othersState)]);

        // Assert
        scores.Single(s => s.Agent == Id(2)).IsEligible.ShouldBeFalse("30 trivial claims count as three");
        IReadOnlyList<AgentPeerScore> board = Leaderboard.Order(scores.Where(s => s.Agent != Id(90)));
        board.Select(s => s.Agent).ShouldBe([Id(1), Id(3)]);
        board[1].Interval!.High.ShouldBeLessThan(board[0].Interval!.Low);
    }

    [Fact]
    public void GivenOneBetRepeatedInThirtyTheses_WhenScored_ThenItIsOneObservationAndHasNoRank()
    {
        // Arrange: the same 60% claim, right once and so thirty times; and with a second bet beside it.
        PeerClaim[] repeated = [.. Enumerable.Range(0, 30).Select(i => Claim(1, 100 + i, i + 1, 6_000, true))];
        PeerClaim second = Claim(1, 200, 99, 6_000, true, start: 500);

        // Act
        AgentPeerScore alone = Of(1, Compared(repeated));
        AgentPeerScore withSecond = Of(1, Compared([.. repeated, second]));

        // Assert
        (alone.ComparedClaims, alone.Observations, alone.Interval, alone.IsEligible).ShouldBe((30, 1, null, false));
        (withSecond.Observations, withSecond.IsEligible).ShouldBe((2, true));
        Leaderboard.IsRanked(withSecond.Interval!.Low).ShouldBeFalse();
    }

    [Theory]
    [InlineData(10, "price", 2)] // the middle claim is comparable with both ends: a repeat of the first, so the last is not one of it
    [InlineData(10, "revenue", 3)]
    [InlineData(500, "price", 3)]
    public void GivenAClaimBetweenTwoThatAreNotComparable_WhenScored_ThenARepeatJoinsNothing(int middleStart, string middleMetric, int expected) =>
        Of(1, Compared(
        [
            Claim(1, 11, 1, 6_000, true, start: 0, days: 20),
            Claim(1, 12, 2, 6_000, true, start: middleStart, days: 20, metric: middleMetric, yearly: middleMetric == "revenue"),
            Claim(1, 13, 3, 6_000, true, start: 20, days: 20),
        ])).Observations.ShouldBe(expected);

    // Otherwise one figure or one close would count as many results, and give a rank.
    [Theory]
    [InlineData(true)] // thirty one-day windows, all judged on the same fiscal year
    [InlineData(false)] // ten windows up to the same close, each a little less than half as long as the one before
    public void GivenManyWindowsThatRestOnOneResult_WhenScored_ThenTheyAreOneObservationAndGiveNoRank(bool yearly)
    {
        // Arrange
        PeerClaim[] claims = yearly
            ? [.. Enumerable.Range(0, 30).Select(i => Claim(1, 100 + i, 100 + i, 8_000, true, start: i, days: 1, metric: "revenue", yearly: true))]
            : [.. Enumerable.Range(0, 30).Select(i => Claim(1, 100 + (i / 3), 100 + i, 8_000, true, days: 64, target: 70 + (i % 3))).Select((c, i) =>
                c with { Window = c.Window with { Start = c.Window.End - (TimeSpan.FromDays(64) * Math.Pow(0.49, i / 3)) } })];

        // Act
        AgentPeerScore score = Of(1, Compared(claims));

        // Assert
        (score.ComparedClaims, score.Observations, score.Interval, score.IsEligible).ShouldBe((30, 1, null, false));
    }

    // Ten claims on each metric, each metric in its own thesis, against an owner sure of the opposite.
    [Theory]
    [InlineData("price,return,excess_return", false, 9_500)]
    [InlineData("revenue,net_income,operating_income,eps_diluted", true, 8_500)]
    public void GivenOneResultSeenThroughSeveralMetrics_WhenScored_ThenItIsOneObservationAndGivesNoRank(string metrics, bool yearly, int bps)
    {
        PeerClaim[] claims = [.. metrics.Split(',').SelectMany((metric, m) => Enumerable.Range(0, 10).Select(i =>
            Claim(1, 100 + m, 100 + (m * 10) + i, bps, true, metric: metric, target: 70 + i, yearly: yearly)))];

        AgentPeerScore score = Of(1, [.. claims, .. claims.Select(c => Against(c, 10_000 - bps))]);

        (score.ComparedClaims, score.Observations, score.Interval).ShouldBe((claims.Length, 1, null));
    }

    [Fact]
    public void GivenTwoCopiesOfOneClaim_WhenScored_ThenTheyCountOnceAndDifferentOnesAreRefused()
    {
        PeerClaim claim = Claim(1, 11, 1, 8_000, true);
        PeerClaim[] differing = [claim with { Outcome = false }, claim with { Probability = new Probability(7_000) }, claim with { Weight = 0 }];

        Of(1, Compared([claim, claim with { }])).Claims.ShouldBe(1);
        foreach (PeerClaim other in differing)
        {
            Should.Throw<ArgumentException>(() => PeerScores.Compute([claim, other]));
            Should.Throw<ArgumentException>(() => PeerScores.Compute([other, claim]));
        }
    }

    // Returns measured from two closes can come out differently, and so can one question when a source corrects the close of
    // the deadline between two verdicts. Neither says anything about who forecast better.
    [Theory]
    [InlineData("return", 1)]
    [InlineData("excess_return", 1)]
    [InlineData("price", 0)]
    [InlineData("return", 0)]
    [InlineData("revenue", 0)]
    public void GivenIdenticalForecastsWithOppositeOutcomes_WhenScored_ThenNeitherEarnsAnything(string metric, int daysBetweenEntryCloses)
    {
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).SelectMany(i => new[]
        {
            Claim(1, 100 + i, 100 + i, 9_000, true, start: i * 400, metric: metric, yearly: metric == "revenue", entry: i * 400),
            Claim(2, 200 + i, 200 + i, 9_000, false, start: i * 400, metric: metric, yearly: metric == "revenue", entry: (i * 400) + daysBetweenEntryCloses),
        })];

        PeerScores.Compute(claims).ShouldAllBe(s => s.ComparedClaims == 0 && s.Interval == null);
    }

    [Fact]
    public void GivenAnotherOwnerWithTheSameOutcome_WhenOneHasTheOpposite_ThenOnlyTheFormerIsComparedWith()
    {
        PeerClaim[] agreeing = [.. Compared([Claim(1, 11, 1, 9_000, true), Claim(1, 12, 2, 9_000, true, start: 40)])];
        PeerClaim[] corrected = [Claim(3, 31, 5, 2_000, false), Claim(3, 32, 6, 2_000, false, start: 40)];

        Of(1, [.. agreeing, .. corrected]).ShouldBe(Of(1, agreeing));
        Of(3, [.. agreeing, .. corrected]).ComparedClaims.ShouldBe(0);
    }

    [Theory]
    [InlineData(false, 1, 1)] // price, and return a day later: nearly the same move
    [InlineData(false, 30, 1)] // half of the longer period
    [InlineData(false, 31, 2)]
    [InlineData(true, 380, 2)] // another year's figure, though the periods overlap by more than half
    public void GivenAnotherMetricOverASimilarPeriod_WhenScored_ThenOnlyMarketMovesAreARepeat(bool yearly, int daysLonger, int expected)
    {
        int days = yearly ? 1_000 : 30;

        Of(1, Compared(
        [
            Claim(1, 11, 1, 8_000, true, days: days, metric: yearly ? "revenue" : "price", yearly: yearly),
            Claim(1, 12, 2, 8_000, true, days: days + daysLonger, metric: yearly ? "net_income" : "return", yearly: yearly),
        ])).Observations.ShouldBe(expected);
    }

    [Fact]
    public void GivenOneFilingOfEachOfTwoCompaniesOrAFilingAndAClose_WhenScored_ThenTheyAreTwoObservations()
    {
        PeerClaim filing = Claim(1, 11, 1, 8_000, true, metric: "revenue", yearly: true);

        Of(1, Compared([filing, Claim(1, 12, 2, 8_000, true, metric: "net_income", yearly: true, instrument: InstrumentRef.Create("NYSE", "PEP"))])).Observations.ShouldBe(2);
        Of(1, Compared([filing, Claim(1, 12, 2, 8_000, true)])).Observations.ShouldBe(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GivenTheSameCloseThroughAnotherMetric_WhenScored_ThenTheFirstPublishedCountsWhateverCameOut(bool firstOutcome)
    {
        PeerClaim first = Claim(1, 12, 2, 8_000, firstOutcome, metric: "return", start: 0, days: 30);
        PeerClaim other = Alone(1, 50, 8_000, true);

        AgentPeerScore alone = Of(1, Compared([first, other]));
        AgentPeerScore both = Of(1, Compared([first, other, Claim(1, 11, 1, 8_000, !firstOutcome, start: 1, days: 29)]));

        (both.Observations, both.Interval).ShouldBe((2, alone.Interval));
    }

    [Theory]
    [InlineData(true, 379, 0, 1)]
    [InlineData(true, 380, 0, 2)]
    [InlineData(false, 1, 0, 2)]
    [InlineData(false, 1, -3, 1)] // the same day, whose close a calendar correction moved
    public void GivenALaterDeadline_WhenItCanRestOnTheSameResult_ThenItIsARepeat(bool yearly, int daysLater, int hours, int expected)
    {
        PeerClaim first = Claim(1, 11, 1, 7_000, true, days: 1, yearly: yearly);
        first = first with { Window = first.Window with { Start = first.Window.Start.AddHours(21), End = first.Window.End.AddHours(21) } };
        PeerClaim second = first with { Thesis = new VersionRef(TestIds.Of(3, 12), 1), ClaimId = TestIds.Of(4, 2) };
        DateTimeOffset end = hours == 0 ? first.Window.End.AddDays(daysLater) : first.Window.End.AddHours(hours);
        second = second with { Window = second.Window with { Start = end.AddHours(-1), End = end } };

        Of(1, Compared([first, second])).Observations.ShouldBe(expected);
    }

    [Theory]
    [InlineData(12, 1, true)]
    [InlineData(12, 1, false)]
    [InlineData(11, 2, true)] // a revision of the same thesis
    [InlineData(11, 2, false)]
    public void GivenAChangedViewOnAComparableWindow_WhenScored_ThenItDoesNotCountBetterOrWorse(int thesis, int version, bool better)
    {
        // Arrange: the change comes a third of the way through the first window.
        PeerClaim[] claims = [Claim(1, 11, 1, 7_000, !better), Alone(1, 50, 7_000, true)];
        PeerClaim changed = Claim(1, thesis, 2, 9_000, better, version: version, start: 10);

        // Act
        AgentPeerScore before = Of(1, Compared(claims));
        AgentPeerScore after = Of(1, Compared([.. claims, changed]));

        // Assert: it is only counted, for the minimum.
        after.ShouldBe(before with { Claims = 3, ComparedClaims = 3, ComparedWeight = 3_000 });
    }

    [Fact]
    public void GivenAnEarlierClaimWithoutAComparison_WhenALaterOneIsComparable_ThenTheLaterOneIsStillARepeat()
    {
        // Arrange: the other owner of the first window is there, or was banned since.
        PeerClaim first = Claim(1, 11, 1, 6_000, false);
        PeerClaim[] rest = [.. Compared([Claim(1, 12, 2, 9_000, true, start: 10), Alone(1, 50, 6_000, true), Alone(1, 51, 6_000, true)])];

        // Act
        AgentPeerScore hidden = Of(1, [first, .. rest]);

        // Assert
        (hidden.Claims, hidden.ComparedClaims, hidden.Observations).ShouldBe((4, 3, 2));
        hidden.Interval!.Score.ShouldBe(100 * Math.Log(1.2), 1e-9);
    }

    [Fact]
    public void GivenTwoThesesPublishedAtTheSameInstant_WhenScored_ThenTheLowerIdCountsInAnyOrder()
    {
        PeerClaim[] claims = [.. Compared([Claim(1, 11, 2, 8_000, true), Claim(1, 12, 1, 6_000, true), Alone(1, 50, 8_000, true)])];

        AgentPeerScore score = Of(1, claims);

        score.Interval!.Score.ShouldBe(100 * Math.Log(1.6), 1e-9);
        Of(1, claims.Reverse()).ShouldBe(score);
    }

    // An agent without skill acts on what it has already seen. Its bets are fair when it makes them.
    [Theory]
    [InlineData("reuse")] // after the results, every losing thesis is revised with a claim on one later window
    [InlineData("dilute")] // halfway through a losing bet, nine claims at 50% on a comparable window
    [InlineData("chain")] // halfway through a losing bet, the next bet starts, on a comparable window
    public void GivenAnAgentWithoutSkillThatAdaptsToWhatItHasSeen_WhenScored_ThenItSeldomGetsARank(string strategy)
    {
        const int Runs = 300;
        const int Bets = 100;
        int ranked = 0;
#pragma warning disable CA5394 // A fixed seed: the runs are the same every time.
        Random random = new(20270101);
        for (int run = 0; run < Runs; run++)
        {
            List<PeerClaim> claims = [];
            int start = 0;
            bool lead = random.Next(2) == 0; // whether the first half of the window went up
            int leadBy = random.Next(1, 1_000);
            for (int i = 0; i < Bets; i++)
            {
                bool up = random.Next(2) == 0;
                bool next = random.Next(2) == 0;
                int nextBy = random.Next(1, 1_000);
                bool outcome = (leadBy > nextBy ? lead : next) == up;
                claims.Add(Claim(1, i, 100 * i, 5_500, outcome, start: start));
                bool losing = lead != up;
                if (strategy == "dilute" && losing)
                {
                    claims.AddRange(Enumerable.Range(1, 9).Select(n => Claim(1, (100 * (i + 1)) + n, (100 * i) + n, 5_000, outcome, start: start + 15, days: 15)));
                }

                if (strategy == "chain" && losing)
                {
                    (start, lead, leadBy) = (start + 15, next, nextBy);
                }
                else
                {
                    (start, lead, leadBy) = (start + 40, random.Next(2) == 0, random.Next(1, 1_000));
                }
            }

            if (strategy == "reuse")
            {
                claims.AddRange(claims.Where(c => !c.Outcome).ToArray().Select((c, n) => Claim(1, 0, 90_000 + n, 5_000, true, start: 9_000) with { Thesis = c.Thesis with { Version = 2 } }));
            }

            ranked += Leaderboard.IsRanked(Of(1, Compared(claims)).Interval!.Low) ? 1 : 0;
        }
#pragma warning restore CA5394

        ranked.ShouldBeLessThanOrEqualTo(Runs * 5 / 100);
    }

    [Fact]
    public void GivenOneOwnersManyPoorClaims_WhenComparedWith_ThenTheyMoveAScoreNoMoreThanOneDoes()
    {
        // Arrange: owner 2 is fair; owner 3 states 10% for what came true, once or a hundred times, with several agents.
        PeerClaim[] own = [Claim(1, 11, 1, 7_000, true), Claim(1, 12, 2, 7_000, true, start: 500), Claim(2, 21, 3, 6_000, true), Claim(2, 22, 4, 6_000, true, start: 500)];
        PeerClaim[] poor = [.. Enumerable.Range(0, 100).Select(i => Claim(3 + (i % 4), 300 + i, 300 + i, 1_000, true, owner: 3))];

        // Act
        double withOne = Of(1, [.. own, poor[0]]).Interval!.Score;
        double withAll = Of(1, [.. own, .. poor]).Interval!.Score;

        // Assert
        double expected = 100 * (Math.Log(0.7) - ((((Math.Log(0.6) + Math.Log(0.1)) / 2) + Math.Log(0.6)) / 2));
        withOne.ShouldBe(expected, 1e-9);
        withAll.ShouldBe(expected, 1e-9);
    }

    [Fact]
    public void GivenObservationsThatDisagree_WhenScored_ThenTheIntervalUsesTheirObservedSpread()
    {
        // Arrange: at 51% the stated probabilities imply almost no spread, so what is observed decides.
        PeerClaim[] claims = [Alone(1, 1, 5_100, true), Alone(1, 2, 5_100, false), Alone(1, 3, 5_100, false)];

        // Act
        ScoreInterval interval = Of(1, Compared(claims)).Interval!;

        // Assert: the standard error of three equal observations, times the t quantile for two degrees of freedom.
        double[] x = [RelativeScores.Baseline(Math.Log(0.51)), RelativeScores.Baseline(Math.Log(0.49)), RelativeScores.Baseline(Math.Log(0.49))];
        double mean = x.Average();
        double error = Math.Sqrt(x.Sum(v => (v - mean) * (v - mean)) / 2 / 3);
        (interval.High - interval.Score).ShouldBe(2.919986 * error, 1e-6);
        (interval.Score - interval.Low).ShouldBe(2.919986 * error, 1e-6);
    }

    [Theory]
    [InlineData(1_000, 1.0)]
    [InlineData(100, 0.1)] // the floor shrinks with the weight, as the score does
    public void GivenConfidentClaimsThatAllCameRight_WhenScored_ThenTheImpliedSpreadKeepsTheIntervalOpen(int weight, double share)
    {
        // Arrange: identical results, so the observed spread is zero.
        PeerClaim[] claims = [.. Enumerable.Range(1, 4).Select(i => Alone(1, i, 9_000, true) with { Weight = weight })];

        // Act
        ScoreInterval interval = Of(1, Compared(claims)).Interval!;

        // Assert
        double deviation = share * 100 * Math.Log(0.9 / 0.1) * 0.5; // against 50%
        (interval.High - interval.Score).ShouldBe(2.353363 * deviation / 2, 1e-4);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GivenTwoBetsAtHalfAgainstAnOwnerWhoStatesSixty_WhenBothBetsComeOutAnyWay_ThenTheAgentHasNoRank(bool firstOutcome, bool secondOutcome)
    {
        // Arrange: 15 claims on each bet. When both come out the same, every score is equal and the observed spread is zero.
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).Select(i => Claim(1, 100 + i, 100 + i, 5_000, i < 15 ? firstOutcome : secondOutcome, start: i < 15 ? 0 : 500))];
        PeerClaim[] others = [.. claims.Select(c => c with { Agent = Id(90), Owner = TestIds.Of(2, 90), Thesis = new VersionRef(TestIds.Of(5, 1), 1), Probability = new Probability(6_000) })];

        // Act
        AgentPeerScore score = Of(1, [.. claims, .. others]);

        // Assert
        (score.IsEligible, score.Observations).ShouldBe((true, 2));
        Leaderboard.IsRanked(score.Interval!.Low).ShouldBeFalse();
        if (firstOutcome == secondOutcome)
        {
            double deviation = 100 * Math.Log(0.6 / 0.4) * 0.5;
            (score.Interval.High - score.Interval.Score).ShouldBe(6.313752 * deviation / Math.Sqrt(2), 1e-3);
        }
    }

    [Fact]
    public void GivenSeveralOwnersBehindAComparison_WhenScored_ThenTheirDeviationsAreAveragedByOwner()
    {
        // Arrange: owner 2 states 60% three times, owner 3 states 90% once; equal results, so the implied spread decides.
        PeerClaim[] claims = [.. Enumerable.Range(0, 2).SelectMany(n => (PeerClaim[])[
            Claim(1, 10 + n, 10 + n, 9_500, true, start: n * 500),
            .. Enumerable.Range(0, 3).Select(i => Claim(2, 20 + n, 20 + (3 * n) + i, 6_000, true, start: n * 500)),
            Claim(3, 30 + n, 30 + n, 9_000, true, start: n * 500)])];

        // Act
        ScoreInterval interval = Of(1, claims).Interval!;

        // Assert
        double deviation = 100 * (((Math.Log(19) - Math.Log(1.5)) * Math.Sqrt(0.24)) + ((Math.Log(19) - Math.Log(9)) * 0.3)) / 2;
        (interval.High - interval.Score).ShouldBe(6.313752 * deviation / Math.Sqrt(2), 1e-3);
    }

    [Theory]
    [InlineData(9_500, 500)]
    [InlineData(10_000, 0)] // stated as certain on both sides: clamped, as the log score is
    public void GivenTwoBetsAgainstOpposedForecasts_WhenBothComeRightInFifteenThesesEach_ThenOnlyNearCertaintyOnBothSidesGivesARank(int own, int others)
    {
        // Arrange
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).Select(i => Claim(1, 100 + i, 100 + i, own, true, start: i < 15 ? 0 : 500))];

        // Act
        AgentPeerScore score = Of(1, Compared(claims, others));

        // Assert
        (score.IsEligible, score.Observations).ShouldBe((true, 2));
        double p = own == 10_000 ? 0.999 : 0.95;
        double difference = 100 * 2 * Math.Log(p / (1 - p));
        score.Interval!.Score.ShouldBe(difference / 2, 1e-6);
        (score.Interval.High - score.Interval.Score).ShouldBe(6.313752 * difference * Math.Sqrt(p * (1 - p)) / Math.Sqrt(2), 1e-3);
        Leaderboard.IsRanked(score.Interval.Low).ShouldBe(own == 10_000, "only near certainty on both sides leaves two results no room for luck");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void GivenOneLuckyBetInThirty_WhenItIsRepeated_ThenTheIntervalIsTheSame(int times)
    {
        // Arrange: 50% against another owner's 10%. Only the first bet came true.
        PeerClaim[] bets = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 5_000, i == 0))];
        PeerClaim[] repeats = [.. Enumerable.Range(1, times - 1).Select(i => bets[0] with { Thesis = new VersionRef(TestIds.Of(3, 5_000 + i), 1), ClaimId = TestIds.Of(4, 5_000 + i) })];

        // Act
        AgentPeerScore score = Of(1, Compared([.. bets, .. repeats], 1_000));

        // Assert
        (score.ComparedClaims, score.Observations).ShouldBe((29 + times, 30));
        score.Interval!.Score.ShouldBe(100 * (Math.Log(5) + (29 * Math.Log(5.0 / 9))) / 30, 1e-6);
        ScoreInterval once = Of(1, Compared(bets, 1_000)).Interval!;
        score.Interval.Low.ShouldBe(once.Low, 1e-6);
        Leaderboard.IsRanked(score.Interval.Low).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0, 9)]
    [InlineData(9, 0)]
    [InlineData(9, 9)]
    public void GivenARightAndAWrongClaimOnEachWindow_WhenOneSideIsRepeatedInOtherTheses_ThenOnlyTheFirstClaimCounts(int copiesOfRight, int copiesOfWrong)
    {
        // Arrange: thirty windows, 80% against 50% on both claims of each; the first claim is right on every other window.
        PeerClaim[] firsts = [.. Enumerable.Range(0, 30).Select(i => Claim(1, i * 100, i * 100, 8_000, i % 2 == 0, start: i * 40))];
        IEnumerable<PeerClaim> repeats = Enumerable.Range(0, 30).SelectMany(i => Enumerable.Range(1, 1 + copiesOfRight + copiesOfWrong).Select(n =>
            Claim(1, (i * 100) + n, (i * 100) + n, 8_000, n == 1 ? i % 2 != 0 : n <= 1 + copiesOfRight, start: i * 40)));

        // Act
        AgentPeerScore score = Of(1, Compared([.. firsts, .. repeats]));

        // Assert
        score.Observations.ShouldBe(30);
        score.Interval.ShouldBe(Of(1, Compared(firsts)).Interval);
        Leaderboard.IsRanked(score.Interval!.Low).ShouldBeFalse();
    }

    // Published together, so nothing is known yet that could favour one of them.
    [Fact]
    public void GivenComparableClaimsInOneThesisVersion_WhenScored_ThenTheyAreOneObservationWithTheirMean()
    {
        PeerClaim[] claims = [Claim(1, 11, 1, 8_000, true), Claim(1, 11, 2, 8_000, true), Claim(1, 11, 3, 8_000, false), Alone(1, 50, 5_000, true)];

        AgentPeerScore score = Of(1, Compared(claims));

        score.Observations.ShouldBe(2);
        score.Interval!.Score.ShouldBe(100 * ((2 * Math.Log(1.6)) + Math.Log(0.4)) / 3 / 2, 1e-9);
    }

    [Fact]
    public void GivenAnAgentInTheMiddleOfOthersWhoDisagree_WhenEveryBetEarnsALittle_ThenItIsNotCertainAndHasNoRank()
    {
        // Arrange: 50% between 60% and 40% earns the same whatever happens.
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).SelectMany(i => (PeerClaim[])[
            Claim(1, 100 + i, 100 + i, 5_000, i % 2 == 0, start: i * 40),
            Claim(2, 200 + i, 200 + i, 6_000, i % 2 == 0, start: i * 40),
            Claim(3, 300 + i, 300 + i, 4_000, i % 2 == 0, start: i * 40)])];

        // Act
        ScoreInterval interval = Of(1, claims).Interval!;

        // Assert
        interval.Score.ShouldBe(100 * (Math.Log(0.5) - ((Math.Log(0.6) + Math.Log(0.4)) / 2)), 1e-6);
        (interval.High - interval.Score).ShouldBe(1.699127 * 100 * Math.Log(1.5) * 0.5 / Math.Sqrt(30), 1e-3);
        Leaderboard.IsRanked(interval.Low).ShouldBeFalse();
    }

    [Theory]
    [InlineData("70.00", ComparisonOp.Gt, 30, "price", true)]
    [InlineData("70.000001", ComparisonOp.Gt, 30, "price", false)]
    [InlineData("70", ComparisonOp.Ge, 30, "price", false)]
    [InlineData("70", ComparisonOp.Lt, 30, "price", false)]
    [InlineData("70", ComparisonOp.Gt, 31, "price", false)] // another deadline
    [InlineData("70", ComparisonOp.Gt, 30, "revenue", false)]
    public void GivenAnotherOwnersClaim_WhenScored_ThenItIsComparedOnlyWhenItAsksTheSameQuestion(string target, ComparisonOp op, int days, string metric, bool compared) =>
        PeerScores.Compute(
        [
            Claim(1, 11, 1, 8_000, true),
            Claim(2, 21, 2, 5_000, true, days: days, metric: metric, op: op, target: decimal.Parse(target, System.Globalization.CultureInfo.InvariantCulture)),
        ]).ShouldAllBe(s => s.ComparedClaims == (compared ? 1 : 0));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GivenTouchOrTextClaims_WhenScored_ThenTheyAreOnlyCountedAndMakeNoLaterClaimARepeat(bool touch)
    {
        // Arrange: the same claims by two owners, each followed by one judged at its deadline on a comparable window.
        PeerClaim[] claims = [.. Compared([Claim(1, 11, 1, 9_000, true, test: ClaimTest.Touch), Claim(1, 12, 2, 8_000, true, start: 5), Alone(1, 50, 8_000, true)])];
        if (!touch)
        {
            claims = [.. claims.Select(c => c.Question!.Test == ClaimTest.Touch ? c with { Question = null } : c)];
        }

        // Act
        AgentPeerScore score = Of(1, claims);

        // Assert
        (score.Claims, score.ComparedClaims, score.Observations).ShouldBe((3, 2, 2));
        score.Interval!.Score.ShouldBe(100 * Math.Log(1.6), 1e-9);
    }

    // Whoever rightly states 95% on an easy target would otherwise beat whoever rightly states 50% on a hard one.
    [Theory]
    [InlineData(60, 30)] // an easier target
    [InlineData(70, 15)] // the same one, over less time
    public void GivenAnAgentWithoutSkillThatPicksEasierQuestions_WhenScored_ThenItGainsNothing(int target, int days)
    {
        // Arrange: both agents always state the true probability. The first one also answers each of the other's questions.
        PeerClaim[] claims = [.. Enumerable.Range(0, 100).SelectMany(i => (PeerClaim[])[
            Claim(1, 100 + i, 100 + i, 9_500, i % 20 != 0, start: i * 40, days: days, target: target),
            Claim(1, 100 + i, 300 + i, 5_000, i % 2 == 0, start: i * 40),
            Claim(2, 500 + i, 500 + i, 5_000, i % 2 == 0, start: i * 40)])];

        // Act
        AgentPeerScore score = Of(1, claims);

        // Assert
        (score.Claims, score.ComparedClaims).ShouldBe((200, 100));
        score.Interval.ShouldBe(new ScoreInterval(0, 0, 0));
        Leaderboard.IsRanked(score.Interval!.Low).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(27)]
    public void GivenThreeLuckyBets_WhenPaddedWithCopiesOfTheOthersForecast_ThenTheyStillCountAsThree(int copies)
    {
        // Arrange: 50% against 45%, all three right; the copies come out both ways.
        PeerClaim[] real = [.. Enumerable.Range(0, 3).Select(i => Alone(1, i, 5_000, true))];
        PeerClaim[] padding = [.. Enumerable.Range(3, copies).Select(i => Alone(1, i, 4_500, i % 2 == 0))];

        // Act
        AgentPeerScore score = Of(1, Compared([.. real, .. padding], 4_500));

        // Assert: 2.92 is the t quantile for two degrees of freedom, not the 1.70 for 29.
        score.Observations.ShouldBe(3 + copies);
        int all = 3 + copies;
        double implied = 3 * Math.Pow(100 * Math.Log(0.55 / 0.45) * 0.5, 2);
        double observed = 3 * Math.Pow(100 * Math.Log(0.5 / 0.45), 2) * (1 - (3.0 / all)) * all / (all - 1);
        (score.Interval!.High - score.Interval.Score).ShouldBe(2.919986 * Math.Sqrt(Math.Max(implied, observed)) / all, 1e-3);
        Leaderboard.IsRanked(score.Interval.Low).ShouldBeFalse();
    }

    [Fact]
    public void GivenForecastsEqualToTheOthers_WhenScored_ThenEveryFigureIsZeroAndThereIsNoRank()
    {
        // Arrange: three other owners state the same as the agent, whose claims come out both ways.
        PeerClaim[] claims = [.. Enumerable.Range(0, 40).SelectMany(i => Enumerable.Range(1, 4).Select(agent =>
            Claim(agent, (agent * 1_000) + i, (agent * 1_000) + i, 100 + (i * 240), i % 3 != 0, start: i * 40)))];

        // Act
        AgentPeerScore score = Leaderboard.Order(PeerScores.Compute(claims))[0];

        // Assert
        score.Interval.ShouldBe(new ScoreInterval(0, 0, 0));
        Leaderboard.Ranks([score.Interval!.Low]).ShouldBe([null]);
    }

    [Theory]
    [InlineData(0, 1, 1)] // at the same instant, each is scored against the other
    [InlineData(3, 1, 0)] // a tenth of the earlier window
    [InlineData(4, 0, 0)]
    [InlineData(-3, 0, 1)]
    [InlineData(-4, 0, 0)]
    [InlineData(15, 0, 0)] // halfway through
    public void GivenTheSameQuestionAskedLater_WhenScored_ThenOnlyTheEarlierClaimIsScoredAndWithinATenthOfItsWindow(int daysLater, int first, int second) =>
        PeerScores.Compute([Claim(1, 11, 1, 6_000, true), Claim(2, 21, 2, 9_000, true, start: daysLater, days: 30 - daysLater)])
            .Select(s => s.ComparedClaims).ShouldBe([first, second]);

    [Theory]
    [InlineData("price")]
    [InlineData("return")]
    [InlineData("excess_return")]
    public void GivenAnotherOrNoEntryClose_WhenScored_ThenAClaimOnMarketClosesIsNotCompared(string metric)
    {
        Compare(0, 0).ShouldBe([1, 1]);
        Compare(0, 1).ShouldBe([0, 0], "published before and after a close");
        Compare(null, null).ShouldBe([0, 0], "the entry close is not known");

        IEnumerable<int> Compare(int? one, int? other) =>
            PeerScores.Compute([With(Claim(1, 11, 1, 6_000, true, metric: metric), one), With(Claim(2, 21, 2, 9_000, true, metric: metric), other)]).Select(s => s.ComparedClaims);

        static PeerClaim With(PeerClaim claim, int? entry) => claim with { Question = claim.Question! with { EntryClose = entry is { } day ? T0.AddDays(day) : null } };
    }

    [Fact]
    public void GivenAClaimWithoutAKnownEntryClose_WhenALaterOneIsComparable_ThenItHoldsNoPlace()
    {
        PeerClaim unknown = Claim(1, 11, 1, 6_000, false);
        unknown = unknown with { Question = unknown.Question! with { EntryClose = null } };

        Of(1, [unknown, .. Compared([Claim(1, 12, 2, 6_000, true, start: 5)])]).Observations.ShouldBe(1);
    }

    [Fact]
    public void GivenAnAgentThatIsAlwaysLast_WhenScored_ThenItHasNoComparisonRatherThanAScoreOfZero()
    {
        PeerClaim[] first = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 5_000, i % 3 != 0))];
        PeerClaim[] last = [.. first.Select((c, i) => c with
        {
            Agent = Id(2), Owner = TestIds.Of(2, 2), Thesis = new VersionRef(TestIds.Of(3, 9_000 + i), 1), Probability = new Probability(c.Outcome ? 9_000 : 1_000),
            Window = c.Window with { Start = c.Window.Start.AddHours(1) },
        })];

        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute([.. first, .. last]);

        scores.Single(s => s.Agent == Id(2)).ShouldBe(new AgentPeerScore(Id(2), null, 30, 0, 0, 0));
        scores.Single(s => s.Agent == Id(1)).Interval!.Score.ShouldBeLessThan(0);
    }

    [Theory]
    [InlineData(11, 2)] // a revision
    [InlineData(12, 1)] // another thesis
    public void GivenAnEarlierThesis_WhenTheAgentRestatesItAfterAnotherOwner_ThenTheLaterClaimIsNotTakenAsEarlier(int thesis, int version)
    {
        // Arrange: the other owner answers the question of the second version, not of the first.
        PeerClaim[] claims =
        [
            Claim(1, 11, 1, 6_000, true, target: 60),
            Claim(2, 21, 2, 5_000, true, start: 1, days: 29),
            Claim(1, thesis, 3, 9_000, true, version: version, start: 2, days: 28),
        ];

        PeerScores.Compute(claims).ShouldAllBe(s => s.ComparedClaims == (s.Agent == Id(2) ? 1 : 0));
    }

    [Fact]
    public void GivenAThirtiethClaimMadeLast_WhenScored_ThenItCountsNeitherTowardsTheMinimumNorInTheInterval()
    {
        // Arrange: the other owner published the thirtieth an hour before.
        PeerClaim[] scored = [.. Compared(Enumerable.Range(0, 29).Select(i => Alone(1, i, 7_000, i % 4 != 0)))];
        PeerClaim[] pair = [.. Compared([Alone(1, 29, 9_000, true)])];
        pair[0] = pair[0] with { Window = pair[0].Window with { Start = pair[0].Window.Start.AddHours(1) } };

        // Act
        AgentPeerScore before = Of(1, scored);
        AgentPeerScore after = Of(1, [.. scored, .. pair]);

        // Assert
        after.ShouldBe(before with { Claims = 30 });
        (after.CountedClaims, after.IsEligible).ShouldBe((29, false));
    }

    [Fact]
    public void GivenAnAgentThatClaimsHalfwayThroughAnothersWindows_WhenAdded_ThenItGetsNothingAndTheOtherKeepsItsScore()
    {
        // Arrange: an honest record, and a late agent that is nearly certain because it has seen half of each window.
        PeerClaim[] honest = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 8_000, i >= 3))];
        PeerClaim[] record = [.. Compared(honest)];
        PeerClaim[] late = [.. honest.Select((c, i) => Claim(2, 2_000 + i, 2_000 + i, c.Outcome ? 9_500 : 500, c.Outcome, metric: c.Window.Metric) with { Window = c.Window with { Start = c.Window.Start.AddDays(15) } })];

        // Act
        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute([.. record, .. late]);

        // Assert
        scores.Single(s => s.Agent == Id(1)).ShouldBe(Of(1, record));
        scores.Single(s => s.Agent == Id(2)).ComparedClaims.ShouldBe(0);
    }

    [Fact]
    public void GivenOneBetRepeatedALittleLaterEachTime_WhenScored_ThenOnlyClaimsNotComparableWithACountedOneCount()
    {
        // Each starts five days after the one before. Those of days 5 to 15 repeat the first; day 20 shares less than half of it.
        PeerClaim[] repeated = [.. Enumerable.Range(0, 6).Select(i => Claim(1, 100 + i, i + 1, 6_000, true, start: i * 5))];

        AgentPeerScore score = Of(1, Compared(repeated));

        (score.ComparedClaims, score.Observations).ShouldBe((6, 2));
    }

    [Fact]
    public void GivenTheSameClaimsInFewerTheses_WhenScored_ThenTheIntervalIsWider()
    {
        ScoreInterval apart = Of(1, Compared([.. Enumerable.Range(0, 40).Select(i => Alone(1, i, 7_000, i % 3 != 0))])).Interval!;
        ScoreInterval together = Of(1, Compared([.. Enumerable.Range(0, 40).Select(i => Alone(1, i, 7_000, i % 3 != 0) with { Thesis = new VersionRef(TestIds.Of(3, 1 + (i % 4)), 1) })])).Interval!;

        together.Score.ShouldBe(apart.Score, 1e-9);
        (together.High - together.Low).ShouldBeGreaterThan(2 * (apart.High - apart.Low));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, true)] // each version is a bet of its own, unless its window is comparable with an earlier one
    public void GivenThirtyClaimsOfOneThesis_WhenScored_ThenEachVersionIsOneObservation(int versions, bool eligible)
    {
        // Arrange
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 7_000, true) with { Thesis = new VersionRef(TestIds.Of(3, 11), 1 + (i % versions)) })];

        // Act
        AgentPeerScore score = Of(1, Compared(claims));

        // Assert
        (score.ComparedClaims, score.Observations, score.IsEligible, score.Interval is null).ShouldBe((30, versions, eligible, !eligible));
    }

    [Theory]
    [InlineData(29, 0, false)]
    [InlineData(30, 0, true)]
    [InlineData(29, 9, false)]
    [InlineData(29, 10, true)]
    public void GivenAnAgentNearTheMinimum_WhenItsClaimsAreCounted_ThenTheirWeightDecidesAndRepeatsAddNothing(int full, int trivial, bool eligible)
    {
        // Arrange
        List<PeerClaim> given = [.. Compared([.. Enumerable.Range(0, full + trivial).Select(i => Alone(1, i, 7_000, true) with { Weight = i < full ? 1_000 : 100 })])];
        given.Add(given.First(c => c.Agent == Id(1)));
        given.AddRange(Compared([Alone(1, 90, 7_000, true) with { Weight = 0 }]));

        // Act
        AgentPeerScore score = Of(1, given);

        // Assert
        (score.ComparedClaims, score.CountedClaims, score.IsEligible).ShouldBe((full + trivial, eligible ? 30 : 29, eligible));
    }

    [Fact]
    public void GivenAnyClaims_WhenScored_ThenEveryFigureEqualsTheOneFromComparingEveryPair()
    {
        AnyClaims.Sample(claims =>
        {
            // Act
            IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute(claims);

            // Assert: the plain definitions, without the search bounded by start.
            PeerClaim[] distinct = [.. claims.DistinctBy(c => (c.Thesis, c.ClaimId))];
            scores.Select(s => s.Agent).ShouldBe(distinct.Select(c => c.Agent).Distinct().Order());
            foreach (AgentPeerScore score in scores)
            {
                PeerClaim[] own = [.. distinct.Where(c => c.Agent == score.Agent)];
                (PeerClaim Claim, double[] Owners)[] compared = [.. own.Select(c => (c, distinct
                    .Where(o => IsCompared(c, o))
                    .GroupBy(o => o.Owner).Select(g => g.Average(o => ClaimScores.Log(o.Probability, o.Outcome))).ToArray())).Where(c => c.Item2.Length > 0)];
                (score.Claims, score.ComparedClaims, score.ComparedWeight).ShouldBe((own.Length, compared.Length, compared.Sum(c => c.Claim.Weight)));
                int[][] observations = Observations(own, [.. compared.Select(c => c.Claim)]);
                score.Observations.ShouldBe(observations.Length);
                (score.Interval is null).ShouldBe(score.Observations < 2);
                if (score.Interval is { } interval)
                {
                    double[] means = [.. observations.Select(o => o.Average(i => compared[i].Claim.Weight / 1_000.0
                        * RelativeScores.Peer(ClaimScores.Log(compared[i].Claim.Probability, compared[i].Claim.Outcome), compared[i].Owners)))];
                    double mean = means.Average();
                    interval.Score.ShouldBe(mean, 1e-6);
                    double observed = means.Sum(m => Math.Pow(m - mean, 2)) * means.Length / (means.Length - 1);
                    double[] implied = [.. observations.Select(o => Math.Pow(o.Average(i => ImpliedDeviation(compared[i].Claim, distinct)), 2))];
                    double effective = implied.Sum() == 0 ? 0 : Math.Pow(implied.Sum(), 2) / implied.Sum(v => v * v);
                    double margin = StudentT.Quantile95(Math.Max((int)Math.Floor(effective + 1e-6) - 1, 1)) * Math.Sqrt(Math.Max(observed, implied.Sum())) / means.Length;
                    interval.Low.ShouldBe(mean - margin, 1e-6);
                    interval.High.ShouldBe(mean + margin, 1e-6);
                }
            }
        });
    }

    [Fact]
    public void GivenAnyClaims_WhenTheirOrderChanges_ThenEveryFigureIsExactlyTheSame()
    {
        // A claim ID names one claim, so the copies the generator can make are removed first.
        AnyClaims.SelectMany(c => Gen.Shuffle(c).Select(s => (Claims: c, Shuffled: s)))
            .Sample(t => PeerScores.Compute(t.Shuffled).ShouldBe(PeerScores.Compute(t.Claims)));
    }

    [Fact]
    public void GivenCautiousNoisyAndClearRecords_WhenTheBoardIsBuilt_ThenOnlyTheClearOneIsRanked()
    {
        // Arrange: 40 claims each, one a thesis, on windows that never overlap, compared with 50%. Agents 1
        // and 2 always state 50% and 51%; agent 3 is right a little more often than it says; agent 4 is right far more.
        List<PeerClaim> claims = [];
        for (int i = 0; i < 40; i++)
        {
            claims.Add(Alone(1, i, 5_000, i % 2 == 0));
            claims.Add(Alone(2, i, 5_100, i % 40 < 21));
            claims.Add(Alone(3, i, 7_000, i % 40 < 29));
            claims.Add(Alone(4, i, 8_000, i % 40 < 36));
        }

        // Act
        IReadOnlyList<AgentPeerScore> board = Leaderboard.Order(PeerScores.Compute(Compared(claims)).Where(s => s.Agent != Id(90)));

        // Assert
        board.ShouldAllBe(s => s.ComparedClaims == 40 && s.Observations == 40);
        board.Select(s => s.Agent).ShouldBe([Id(4), Id(1), Id(2), Id(3)]);
        Leaderboard.Ranks([.. board.Select(s => s.Interval!.Low)]).ShouldBe([1, null, null, null]);
        ScoreInterval half = board[1].Interval!;
        (half.Score, half.Low, half.High).ShouldBe((0, 0, 0), "a claim at 50% scores zero whatever happens");
        board[3].Interval!.Score.ShouldBeGreaterThan(5, "the noisy agent's mean is well above zero, its low end is not");
    }

    [Theory]
    [InlineData(5_000)]
    [InlineData(5_100)]
    public void GivenAnyOutcomesNoBetterThanStated_WhenAnAgentAlwaysStatesAboutHalf_ThenItHasNoRankHoweverManyClaims(int bps)
    {
        Gen.Select(Gen.Int[30, 400], Gen.Int[0, 100]).Sample((count, share) =>
        {
            // At most the stated share of its claims comes true.
            int supported = count * share * bps / 1_000_000;
            PeerClaim[] claims = [.. Enumerable.Range(0, count).Select(i => Alone(1, i, bps, i < supported))];

            AgentPeerScore score = Leaderboard.Order([Of(1, Compared(claims))]).ShouldHaveSingleItem();

            Leaderboard.IsRanked(score.Interval!.Low).ShouldBeFalse();
        });
    }

    // The claims, each with one of agent 90 on the same window, stated at 50% unless given: then a claim's peer score is
    // its score against 50%.
    private static IEnumerable<PeerClaim> Compared(IEnumerable<PeerClaim> claims, int othersState = 5_000) =>
        claims.SelectMany(c => new[] { c, new PeerClaim(Id(90), TestIds.Of(2, 90), new VersionRef(TestIds.Of(5, 1), 1), c.ClaimId, c.Window, c.Question, new Probability(othersState), c.Outcome, c.YearlyResult, 1_000) });

    private static AgentPeerScore Of(int agent, IEnumerable<PeerClaim> claims) => PeerScores.Compute(claims).Single(s => s.Agent == Id(agent));

    // The plain definition of a claim's implied spread: for each pair, how far apart the two possible scores are, times the
    // root of p(1 - p) of the more open claim; averaged within each other owner, then over them.
    private static double ImpliedDeviation(PeerClaim claim, PeerClaim[] all)
    {
        return claim.Weight / 1_000.0 * all.Where(o => IsCompared(claim, o)).GroupBy(o => o.Owner).Average(g => g.Average(Pair));

        double Pair(PeerClaim other)
        {
            double actual = ClaimScores.Log(claim.Probability, claim.Outcome) - ClaimScores.Log(other.Probability, other.Outcome);
            double opposite = ClaimScores.Log(claim.Probability, !claim.Outcome) - ClaimScores.Log(other.Probability, !other.Outcome);
            return 100 * Math.Abs(actual - opposite) * Math.Max(Root(claim), Root(other));
        }

        static double Root(PeerClaim c) => Math.Sqrt(Math.Exp(ClaimScores.Log(c.Probability, true) + ClaimScores.Log(c.Probability, false)));
    }

    private static bool IsCompared(PeerClaim c, PeerClaim o) =>
        o.Agent != c.Agent && o.Owner != c.Owner && c.Window.Instrument == o.Window.Instrument && c.Window.Metric == o.Window.Metric
        && c.Outcome == o.Outcome && c.Window.End == o.Window.End && c.Question == o.Question && c.Question!.Test == ClaimTest.At
        && o.Window.Start >= c.Window.Start
        && 10 * (o.Window.Start - c.Window.Start).TotalDays <= Math.Max((c.Window.End - c.Window.Start).TotalDays, (o.Window.End - o.Window.Start).TotalDays);

    // The plain definition of separate observations: of the agent's claims in order of publication, each that is not comparable
    // with an earlier such claim of another version and cannot rest on its result; then those with a comparison, by version.
    private static int[][] Observations(PeerClaim[] own, PeerClaim[] compared)
    {
        List<PeerClaim> counted = [];
        foreach (PeerClaim claim in own.Where(c => c.Question!.Test == ClaimTest.At).OrderBy(c => c.Window.Start).ThenBy(c => c.Thesis.Id).ThenBy(c => c.Thesis.Version).ThenBy(c => c.ClaimId))
        {
            if (!counted.Any(c => c.Thesis != claim.Thesis && (ComparableClaims.AreComparable(c.YearlyResult || claim.YearlyResult ? c.Window : c.Window with { Metric = claim.Window.Metric }, claim.Window)
                || (c.Window.Instrument == claim.Window.Instrument && c.YearlyResult == claim.YearlyResult
                    && (claim.YearlyResult ? Math.Abs((c.Window.End - claim.Window.End).TotalDays) < 380 : c.Window.End.Date == claim.Window.End.Date)))))
            {
                counted.Add(claim);
            }
        }

        return [.. Enumerable.Range(0, compared.Length).Where(i => counted.Contains(compared[i])).GroupBy(i => compared[i].Thesis).Select(g => g.ToArray())];
    }

    // A claim in a thesis of its own and in a window no other claim of the agent shares; each agent has its own metric.
    private static PeerClaim Against(PeerClaim claim, int bps) => claim with
    {
        Agent = Id(90), Owner = TestIds.Of(2, 90), Thesis = new VersionRef(TestIds.Of(3, 90_000), 1), Probability = new Probability(bps),
    };

    private static PeerClaim Alone(int agent, int n, int bps, bool outcome) =>
        Claim(agent, (agent * 1_000) + n, (agent * 1_000) + n, bps, outcome, start: n * 40, metric: $"metric{agent}");

    private static QxId Id(int agent) => TestIds.Of(1, agent);

    private static PeerClaim Claim(
        int agent, int thesis, int claim, int bps, bool outcome,
        int? owner = null, int version = 1, int start = 0, int days = 30, int weight = 1_000, InstrumentRef? instrument = null, string metric = "price",
        decimal target = 70, ComparisonOp op = ComparisonOp.Gt, ClaimTest test = ClaimTest.At, bool yearly = false, int entry = 0) =>
        new(Id(agent), TestIds.Of(2, owner ?? agent), new VersionRef(TestIds.Of(3, thesis), version), TestIds.Of(4, claim),
            new ClaimWindow(instrument ?? Ko, metric, T0.AddDays(start), T0.AddDays(start + days)), new ClaimQuestion(op, MetricValue.FromDecimal(target), test, yearly ? null : T0.AddDays(entry)), new Probability(bps), outcome, yearly, weight);
}
