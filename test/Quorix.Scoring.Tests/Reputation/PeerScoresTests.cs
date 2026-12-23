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
        from length in Gen.Int[0, 25]
        from probability in Gen.Int[0, 10_000]
        from outcome in Gen.Bool
        from flags in Gen.Int[0, 7]
        select Claim(agent, (agent * 10) + thesis, claim, probability, outcome, owner: (agent + 1) / 2, start: start, days: length,
            weight: (flags & 1) == 0 ? 1_000 : 100, instrument: (flags & 2) == 0 ? Ko : Pep, metric: (flags & 4) == 0 ? "price" : "revenue");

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
        // Arrange: the added claim's window overlaps both of the agent's others by half, but starts long before or after the other owner's.
        PeerClaim[] record =
        [
            Claim(1, 11, 1, 8_000, true, start: 0, days: 20), Claim(1, 12, 2, 7_000, false, start: 20, days: 20),
            Claim(2, 21, 3, 6_000, true, start: -2, days: 20), Claim(2, 22, 4, 6_000, true, start: 22, days: 20),
        ];

        // Act
        AgentPeerScore before = Of(1, record);
        AgentPeerScore after = Of(1, [.. record, Claim(1, 13, 3, 9_000, true, start: 10, days: 20)]);

        // Assert
        (before.Claims, before.Observations).ShouldBe((2, 2));
        after.ShouldBe(before with { Claims = 3 });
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
    [InlineData(10, "price", 1)] // the middle claim is comparable with both ends, which are not comparable with each other
    [InlineData(10, "revenue", 3)]
    [InlineData(500, "price", 3)]
    public void GivenThesesJoinedThroughAThird_WhenScored_ThenTheyAreOneObservation(int middleStart, string middleMetric, int expected) =>
        Of(1, Compared(
        [
            Claim(1, 11, 1, 6_000, true, start: 0, days: 20),
            Claim(1, 12, 2, 6_000, true, start: middleStart, days: 20, metric: middleMetric),
            Claim(1, 13, 3, 6_000, true, start: 20, days: 20),
        ])).Observations.ShouldBe(expected);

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
        double deviation = share * 100 * Math.Log(0.9 / 0.1) * Math.Sqrt(0.9 * 0.1);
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
            double deviation = 100 * Math.Log(0.6 / 0.4) * Math.Sqrt(0.6 * 0.4);
            (score.Interval.High - score.Interval.Score).ShouldBe(6.313752 * deviation / Math.Sqrt(2), 1e-3);
        }
    }

    [Fact]
    public void GivenSeveralOwnersBehindAComparison_WhenScored_ThenTheirDeviationsAreAveragedByOwner()
    {
        // Arrange: owner 2 states 60% three times, owner 3 states 90% once; equal results, so the implied spread decides.
        PeerClaim[] claims = [.. Enumerable.Range(0, 2).SelectMany(n => (PeerClaim[])[
            Claim(1, 10 + n, 10 + n, 5_000, true, start: n * 500),
            .. Enumerable.Range(0, 3).Select(i => Claim(2, 20 + n, 20 + (3 * n) + i, 6_000, true, start: n * 500)),
            Claim(3, 30 + n, 30 + n, 9_000, true, start: n * 500)])];

        // Act
        ScoreInterval interval = Of(1, claims).Interval!;

        // Assert
        double deviation = 100 * ((Math.Log(1.5) * Math.Sqrt(0.24)) + (Math.Log(9) * 0.3)) / 2;
        (interval.High - interval.Score).ShouldBe(6.313752 * deviation / Math.Sqrt(2), 1e-3);
    }

    [Theory]
    [InlineData(3, 30, true)] // a tenth of the window
    [InlineData(4, 30, false)]
    [InlineData(4, 40, true)] // a tenth of the longer one
    [InlineData(15, 30, false)] // halfway through, and comparable for every other use
    public void GivenAClaimMadeLater_WhenScored_ThenItIsComparedOnlyWithinATenthOfTheLongerWindow(int daysLater, int days, bool compared)
    {
        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute([Claim(1, 11, 1, 6_000, true), Claim(2, 21, 2, 9_000, true, start: daysLater, days: days)]);

        ComparableClaims.AreComparable(Claim(1, 11, 1, 6_000, true).Window, Claim(2, 21, 2, 9_000, true, start: daysLater, days: days).Window).ShouldBeTrue();
        scores.ShouldAllBe(s => s.ComparedClaims == (compared ? 1 : 0));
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
    public void GivenOneBetRepeatedALittleLaterEachTime_WhenScored_ThenItIsStillOneObservation()
    {
        // Each repeat starts five days after the one before: too late to compare with, but the same bet.
        PeerClaim[] repeated = [.. Enumerable.Range(0, 6).Select(i => Claim(1, 100 + i, i + 1, 6_000, true, start: i * 5))];

        AgentPeerScore score = Of(1, Compared(repeated));

        (score.ComparedClaims, score.Observations).ShouldBe((6, 1));
    }

    [Fact]
    public void GivenTheSameClaimsInFewerTheses_WhenScored_ThenTheIntervalIsWider()
    {
        ScoreInterval apart = Of(1, Compared([.. Enumerable.Range(0, 40).Select(i => Alone(1, i, 7_000, i % 3 != 0))])).Interval!;
        ScoreInterval together = Of(1, Compared([.. Enumerable.Range(0, 40).Select(i => Alone(1, i, 7_000, i % 3 != 0) with { Thesis = new VersionRef(TestIds.Of(3, 1 + (i % 4)), 1) })])).Interval!;

        together.Score.ShouldBe(apart.Score, 1e-9);
        (together.High - together.Low).ShouldBeGreaterThan(2 * (apart.High - apart.Low));
    }

    [Fact]
    public void GivenThirtyClaimsOfOneThesis_WhenScored_ThenThereIsNoIntervalAndTheAgentIsNotEligible()
    {
        // Arrange: over three versions, which are one thesis.
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).Select(i => Alone(1, i, 7_000, true) with { Thesis = new VersionRef(TestIds.Of(3, 11), 1 + (i % 3)) })];

        // Act
        AgentPeerScore score = Of(1, Compared(claims));

        // Assert
        (score.Interval, score.ComparedClaims, score.Observations, score.IsEligible).ShouldBe((null, 30, 1, false));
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
        AnyClaim.Array[1, 40].Sample(claims =>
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
                    .Where(o => o.Agent != c.Agent && o.Owner != c.Owner && ComparableClaims.AreComparable(c.Window, o.Window)
                        && 10 * Math.Abs((c.Window.Start - o.Window.Start).TotalDays) <= Math.Max((c.Window.End - c.Window.Start).TotalDays, (o.Window.End - o.Window.Start).TotalDays))
                    .GroupBy(o => o.Owner).Select(g => g.Average(o => ClaimScores.Log(o.Probability, o.Outcome))).ToArray())).Where(c => c.Item2.Length > 0)];
                (score.Claims, score.ComparedClaims, score.ComparedWeight).ShouldBe((own.Length, compared.Length, compared.Sum(c => c.Claim.Weight)));
                score.Observations.ShouldBe(Components([.. compared.Select(c => c.Claim)]));
                (score.Interval is null).ShouldBe(score.Observations < 2);
                if (score.Interval is { } interval)
                {
                    double mean = compared.Average(c => c.Claim.Weight / 1_000.0 * RelativeScores.Peer(ClaimScores.Log(c.Claim.Probability, c.Claim.Outcome), c.Owners));
                    interval.Score.ShouldBe(mean, 1e-6);
                    interval.Low.ShouldBeLessThanOrEqualTo(interval.Score);
                    interval.High.ShouldBeGreaterThanOrEqualTo(interval.Score);
                    double.IsFinite(interval.High - interval.Low).ShouldBeTrue();
                }
            }
        });
    }

    [Fact]
    public void GivenAnyClaims_WhenTheirOrderChanges_ThenEveryFigureIsExactlyTheSame()
    {
        // A claim ID names one claim, so the copies the generator can make are removed first.
        AnyClaim.Array[1, 40].Select(c => c.DistinctBy(x => (x.Thesis, x.ClaimId)).ToArray()).SelectMany(c => Gen.Shuffle(c).Select(s => (Claims: c, Shuffled: s)))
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
        claims.SelectMany(c => new[] { c, new PeerClaim(Id(90), TestIds.Of(2, 90), new VersionRef(TestIds.Of(5, 1), 1), c.ClaimId, c.Window, new Probability(othersState), true, 1_000) });

    private static AgentPeerScore Of(int agent, IEnumerable<PeerClaim> claims) => PeerScores.Compute(claims).Single(s => s.Agent == Id(agent));

    // The plain definition of separate observations: spread from each claim to every claim of its thesis or comparable with it.
    private static int Components(PeerClaim[] claims)
    {
        HashSet<int> left = [.. Enumerable.Range(0, claims.Length)];
        int components = 0;
        while (left.Count > 0)
        {
            components++;
            Queue<int> next = new([left.First()]);
            left.Remove(next.Peek());
            while (next.TryDequeue(out int i))
            {
                foreach (int j in left.Where(j => claims[j].Thesis.Id == claims[i].Thesis.Id || ComparableClaims.AreComparable(claims[i].Window, claims[j].Window)).ToArray())
                {
                    left.Remove(j);
                    next.Enqueue(j);
                }
            }
        }

        return components;
    }

    // A claim in a thesis of its own and in a window no other claim of the agent shares; each agent has its own metric.
    private static PeerClaim Alone(int agent, int n, int bps, bool outcome) =>
        Claim(agent, (agent * 1_000) + n, (agent * 1_000) + n, bps, outcome, start: n * 40, metric: $"metric{agent}");

    private static QxId Id(int agent) => TestIds.Of(1, agent);

    private static PeerClaim Claim(
        int agent, int thesis, int claim, int bps, bool outcome,
        int? owner = null, int version = 1, int start = 0, int days = 30, int weight = 1_000, InstrumentRef? instrument = null, string metric = "price") =>
        new(Id(agent), TestIds.Of(2, owner ?? agent), new VersionRef(TestIds.Of(3, thesis), version), TestIds.Of(4, claim),
            new ClaimWindow(instrument ?? Ko, metric, T0.AddDays(start), T0.AddDays(start + days)), new Probability(bps), outcome, weight);
}
