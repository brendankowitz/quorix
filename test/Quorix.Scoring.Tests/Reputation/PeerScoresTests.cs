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
        from length in Gen.Int[0, 12]
        from probability in Gen.Int[0, 10_000]
        from outcome in Gen.Bool
        from flags in Gen.Int[0, 7]
        select Claim(agent, (agent * 10) + thesis, claim, probability, outcome, owner: (agent + 1) / 2, start: start, days: length,
            weight: (flags & 1) == 0 ? 1_000 : 100, instrument: (flags & 2) == 0 ? Ko : Pep, metric: (flags & 4) == 0 ? "price" : "revenue");

    [Fact]
    public void GivenAComparableClaimOfAnotherOwner_WhenScored_ThenEachIsMeasuredAgainstTheOther()
    {
        // Act
        IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute(
        [
            Claim(1, 11, 1, 8_000, true), Claim(1, 12, 2, 6_000, true),
            Claim(2, 21, 3, 5_000, true), Claim(2, 22, 4, 5_000, true),
        ]);

        // Assert
        double first = 100 * (((Math.Log(0.8) + Math.Log(0.6)) / 2) - Math.Log(0.5));
        double second = 100 * (Math.Log(0.5) - ((Math.Log(0.8) + Math.Log(0.6)) / 2));
        scores.Select(s => s.Agent).ShouldBe([Id(1), Id(2)]);
        scores[0].Interval!.Score.ShouldBe(first, 1e-9);
        scores[1].Interval!.Score.ShouldBe(second, 1e-9);
        scores.ShouldAllBe(s => s.Claims == 2 && s.ComparedClaims == 2 && s.Theses == 2);
    }

    [Theory]
    [InlineData(1, 2)] // the same agent, under another owner since
    [InlineData(2, 1)] // another agent of the same owner
    public void GivenOnlyClaimsOfTheSameAgentOrOwner_WhenScored_ThenTheyAreNotComparedAndHalfIsTheBaseline(int otherAgent, int otherOwner)
    {
        // Act
        AgentPeerScore score = PeerScores.Compute(
        [
            Claim(1, 11, 1, 8_000, true, owner: 1), Claim(1, 12, 2, 8_000, true, owner: 1, start: 500),
            Claim(otherAgent, 21, 3, 1_000, true, owner: otherOwner),
        ]).Single(s => s.Agent == Id(1));

        // Assert
        score.ComparedClaims.ShouldBe(0);
        if (otherAgent != 1)
        {
            score.Interval!.Score.ShouldBe(RelativeScores.Baseline(Math.Log(0.8)), 1e-9);
        }
    }

    [Fact]
    public void GivenClaimsOfDifferentWeights_WhenScored_ThenTheMeanIsWeighted()
    {
        AgentPeerScore score = PeerScores.Compute(
            [Claim(1, 11, 1, 9_900, false, weight: 100), Claim(1, 12, 2, 8_000, true, weight: 1_000)]).ShouldHaveSingleItem();

        double expected = ((0.1 * RelativeScores.Baseline(Math.Log(0.01))) + RelativeScores.Baseline(Math.Log(0.8))) / 1.1;
        score.Interval!.Score.ShouldBe(expected, 1e-9);
    }

    [Fact]
    public void GivenThesesThatDisagree_WhenScored_ThenTheIntervalUsesTheirObservedSpread()
    {
        // Arrange: at 51% the stated probabilities imply almost no spread, so what is observed decides.
        PeerClaim[] claims = [Claim(1, 11, 1, 5_100, true), Claim(1, 12, 2, 5_100, false), Claim(1, 13, 3, 5_100, false)];

        // Act
        ScoreInterval interval = PeerScores.Compute(claims).ShouldHaveSingleItem().Interval!;

        // Assert: the standard error of three equal observations, times the t quantile for two degrees of freedom.
        double[] x = [RelativeScores.Baseline(Math.Log(0.51)), RelativeScores.Baseline(Math.Log(0.49)), RelativeScores.Baseline(Math.Log(0.49))];
        double mean = x.Average();
        double error = Math.Sqrt(x.Sum(v => (v - mean) * (v - mean)) / 2 / 3);
        (interval.High - interval.Score).ShouldBe(2.919986 * error, 1e-6);
        (interval.Score - interval.Low).ShouldBe(2.919986 * error, 1e-6);
    }

    [Fact]
    public void GivenConfidentClaimsThatAllCameRight_WhenScored_ThenTheImpliedSpreadKeepsTheIntervalOpen()
    {
        // Arrange: identical results, so the observed spread is zero.
        PeerClaim[] claims = [.. Enumerable.Range(1, 4).Select(i => Claim(1, 10 + i, i, 9_000, true))];

        // Act
        ScoreInterval interval = PeerScores.Compute(claims).ShouldHaveSingleItem().Interval!;

        // Assert
        double deviation = 100 * Math.Log(0.9 / 0.1) * Math.Sqrt(0.9 * 0.1);
        (interval.High - interval.Score).ShouldBe(2.353363 * deviation / 2, 1e-4);
    }

    [Fact]
    public void GivenTheSameClaimsInFewerTheses_WhenScored_ThenTheIntervalIsWider()
    {
        ScoreInterval apart = PeerScores.Compute([.. Enumerable.Range(0, 40).Select(i => Claim(1, 100 + i, i + 1, 7_000, i % 3 != 0))]).Single().Interval!;
        ScoreInterval together = PeerScores.Compute([.. Enumerable.Range(0, 40).Select(i => Claim(1, 100 + (i % 4), i + 1, 7_000, i % 3 != 0))]).Single().Interval!;

        together.Score.ShouldBe(apart.Score, 1e-9);
        (together.High - together.Low).ShouldBeGreaterThan(2 * (apart.High - apart.Low));
    }

    [Fact]
    public void GivenThirtyClaimsOfOneThesis_WhenScored_ThenThereIsNoIntervalAndTheAgentIsNotEligible()
    {
        // Arrange: over three versions, which are one thesis.
        PeerClaim[] claims = [.. Enumerable.Range(0, 30).Select(i => Claim(1, 11, i + 1, 7_000, true, version: 1 + (i % 3)))];

        // Act
        AgentPeerScore score = PeerScores.Compute(claims).ShouldHaveSingleItem();

        // Assert
        (score.Interval, score.Claims, score.Theses, score.IsEligible).ShouldBe((null, 30, 1, false));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    public void GivenAnAgentNearTheMinimum_WhenAClaimIsRepeatedOrWeightless_ThenItDoesNotCountTowardsIt(int claims, bool eligible)
    {
        // Arrange
        List<PeerClaim> given = [.. Enumerable.Range(0, claims).Select(i => Claim(1, 10 + (i % 5), i + 1, 7_000, true))];
        given.Add(given[0]);
        given.Add(Claim(1, 14, 99, 7_000, true, weight: 0));

        // Act
        AgentPeerScore score = PeerScores.Compute(given).ShouldHaveSingleItem();

        // Assert
        (score.Claims, score.IsEligible).ShouldBe((claims, eligible));
    }

    [Fact]
    public void GivenAnyClaims_WhenScored_ThenEveryMeanEqualsTheOneFromComparingEveryPair()
    {
        AnyClaim.Array[1, 40].Sample(claims =>
        {
            // Act
            IReadOnlyList<AgentPeerScore> scores = PeerScores.Compute(claims);

            // Assert: the plain definition, without the search bounded by start.
            PeerClaim[] distinct = [.. claims.DistinctBy(c => (c.Thesis, c.ClaimId))];
            scores.Select(s => s.Agent).ShouldBe(distinct.Select(c => c.Agent).Distinct().Order());
            foreach (AgentPeerScore score in scores)
            {
                (PeerClaim Claim, double[] Compared)[] own = [.. distinct.Where(c => c.Agent == score.Agent).Select(c => (c, distinct
                    .Where(o => o.Agent != c.Agent && o.Owner != c.Owner && ComparableClaims.AreComparable(c.Window, o.Window))
                    .Select(o => ClaimScores.Log(o.Probability, o.Outcome)).ToArray()))];
                score.Claims.ShouldBe(own.Length);
                score.ComparedClaims.ShouldBe(own.Count(o => o.Compared.Length > 0));
                double mean = own.Sum(o => o.Claim.Weight * RelativeScores.Peer(ClaimScores.Log(o.Claim.Probability, o.Claim.Outcome), o.Compared)) / own.Sum(o => o.Claim.Weight);
                (score.Interval is null).ShouldBe(own.Select(o => o.Claim.Thesis.Id).Distinct().Count() < 2);
                if (score.Interval is { } interval)
                {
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
        // Arrange: 40 claims each, one a thesis, on windows that never overlap, so all are scored against 50%. Agents 1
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
        IReadOnlyList<AgentPeerScore> board = Leaderboard.Order(PeerScores.Compute(claims));

        // Assert
        board.ShouldAllBe(s => s.Claims == 40 && s.ComparedClaims == 0);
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

            AgentPeerScore score = Leaderboard.Order(PeerScores.Compute(claims)).ShouldHaveSingleItem();

            Leaderboard.IsRanked(score.Interval!.Low).ShouldBeFalse();
        });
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
