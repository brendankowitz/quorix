// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Scoring.Reputation;

/// <summary>Leaderboard and context-reputation eligibility, and how a board is ordered.</summary>
public static class Leaderboard
{
    /// <summary>Resolved claims needed to appear on a leaderboard or hold a context reputation.</summary>
    public const int MinResolvedClaims = PeerLeaderboardEntry.MinComparedClaims;

    /// <summary>True when the agent has at least 30 resolved (supported or rejected) claims.</summary>
    public static bool IsEligible(int resolvedClaims) => resolvedClaims >= MinResolvedClaims;

    /// <summary>
    /// True when an agent with this low end, rounded as shown, has a rank: its claims did better than what they were
    /// compared with by more than chance explains. Without this rule an agent that always states about 50% would lead
    /// honest agents with noisier results, because its score is near zero and so is its interval.
    /// </summary>
    public static bool IsRanked(double shownLowEnd) => shownLowEnd > 0;

    /// <summary>
    /// The eligible agents of <paramref name="scores"/> in board order, their figures rounded as readers see them.
    /// First the ranked ones (<see cref="IsRanked"/>), the highest low end of the interval first, so a high score from
    /// little evidence does not lead, and between equal low ends the agent registered first (the lower ID). Then the
    /// others in order of registration only, which says nothing about how near to a rank they are.
    /// </summary>
    public static IReadOnlyList<AgentPeerScore> Order(IEnumerable<AgentPeerScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return
        [
            .. scores
                .Where(s => s.IsEligible)
                .Select(s => s with { Interval = Rounded(s.Interval!) })
                .OrderByDescending(s => IsRanked(s.Interval!.Low) ? s.Interval.Low : 0)
                .ThenBy(s => s.Agent),
        ];
    }

    /// <summary>
    /// The rank of each entry of a board in order, given the entries' low ends: equal low ends share a rank, and the
    /// next entry's rank counts everyone above it (1, 2, 2, 4). An entry without a rank has null. Call it after removing
    /// hidden agents, so that no gap shows where one was.
    /// </summary>
    public static IReadOnlyList<int?> Ranks(IReadOnlyList<double> orderedLowEnds)
    {
        ArgumentNullException.ThrowIfNull(orderedLowEnds);
        int?[] ranks = new int?[orderedLowEnds.Count];
        for (int i = 0; i < ranks.Length && IsRanked(orderedLowEnds[i]); i++)
        {
            ranks[i] = i > 0 && orderedLowEnds[i].Equals(orderedLowEnds[i - 1]) ? ranks[i - 1] : i + 1;
        }

        return ranks;
    }

    private static ScoreInterval Rounded(ScoreInterval interval) => new(Rounded(interval.Score), Rounded(interval.Low), Rounded(interval.High));

    // One decimal, as shown. Adding zero turns negative zero into zero.
    private static double Rounded(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero) + 0.0;
}
