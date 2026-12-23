// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Identifiers;
using Quorix.Scoring.Reputation;

namespace Quorix.Scoring.Tests.Reputation;

public sealed class LeaderboardTests
{
    [Fact]
    public void GivenScores_WhenOrdered_ThenTheHighestLowEndLeadsNotTheHighestScore()
    {
        // Arrange: the first scores higher on thin evidence.
        AgentPeerScore thin = Entry(1, 40, -5, 85);
        AgentPeerScore steady = Entry(2, 12, 8, 16);

        // Act / Assert
        Leaderboard.Order([thin, steady]).Select(s => s.Agent).ShouldBe([steady.Agent, thin.Agent]);
    }

    [Fact]
    public void GivenLowEndsEqualAsShown_WhenOrdered_ThenTheAgentRegisteredFirstLeads()
    {
        // 8.04 and 7.96 both show as 8.0.
        IReadOnlyList<AgentPeerScore> board = Leaderboard.Order([Entry(3, 12, 8.04, 16), Entry(1, 11, 7.96, 14), Entry(2, 9, 7.94, 10)]);

        board.Select(s => s.Agent).ShouldBe([Agent(1), Agent(3), Agent(2)]);
        board.Select(s => s.Interval!.Low).ShouldBe([8.0, 8.0, 7.9]);
        Leaderboard.Ranks([.. board.Select(s => s.Interval!.Low)]).ShouldBe([1, 1, 3]);
    }

    [Fact]
    public void GivenAgentsBelowTheMinimum_WhenOrdered_ThenTheyAreLeftOut()
    {
        AgentPeerScore listed = Entry(1, 1, 0, 2);

        Leaderboard.Order([listed, Entry(2, 50, 40, 60) with { Claims = 29 }, Entry(3, 50, 40, 60) with { Interval = null }]).ShouldBe([listed]);
    }

    [Fact]
    public void GivenALowEndJustBelowZero_WhenOrdered_ThenItIsZeroWithoutASignAndTiesWithZero()
    {
        IReadOnlyList<AgentPeerScore> board = Leaderboard.Order([Entry(1, 3, -0.04, 6), Entry(2, 3, 0.04, 6)]);

        board.ShouldAllBe(s => s.Interval!.Low == 0 && !double.IsNegative(s.Interval.Low));
        board[0].Agent.ShouldBe(Agent(1));
    }

    [Fact]
    public void GivenAnyBoardInOrder_WhenRanked_ThenEachRankIsOneMoreThanTheEntriesStrictlyAbove()
    {
        Gen.Int[-5, 5].Array[0, 30].Sample(values =>
        {
            double[] lows = [.. values.Select(v => v / 10.0).OrderDescending()];

            Leaderboard.Ranks(lows).ShouldBe(lows.Select(low => 1 + lows.Count(other => other > low)));
        });
    }

    [Fact]
    public void GivenAnyDegreesOfFreedom_WhenTheQuantileIsRead_ThenItFallsSmoothlyTowardsTheNormalOne()
    {
        Gen.Int[1, 100_000].Sample(n =>
        {
            StudentT.Quantile95(n + 1).ShouldBeLessThan(StudentT.Quantile95(n));
            StudentT.Quantile95(n).ShouldBeGreaterThan(1.644853);
        });
    }

    // Values from integrating the density numerically.
    [Theory]
    [InlineData(1, 6.313752)]
    [InlineData(2, 2.919986)]
    [InlineData(29, 1.699127)]
    [InlineData(30, 1.697261)]
    [InlineData(31, 1.695519)]
    [InlineData(60, 1.670649)]
    [InlineData(120, 1.657651)]
    [InlineData(1_000, 1.646379)]
    public void GivenDegreesOfFreedom_WhenTheQuantileIsRead_ThenItMatchesTheDistribution(int degrees, double expected) =>
        StudentT.Quantile95(degrees).ShouldBe(expected, 2e-6);

    [Fact]
    public void GivenNoDegreesOfFreedom_WhenTheQuantileIsRead_ThenItIsRefused() =>
        Should.Throw<ArgumentOutOfRangeException>(() => StudentT.Quantile95(0));

    private static QxId Agent(int n) => TestIds.Of(1, n);

    private static AgentPeerScore Entry(int agent, double score, double low, double high) =>
        new(Agent(agent), new ScoreInterval(score, low, high), 40, 10, 8);
}
