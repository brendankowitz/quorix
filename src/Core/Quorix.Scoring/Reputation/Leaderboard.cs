// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Leaderboard and context-reputation eligibility, and how a board is ordered.</summary>
public static class Leaderboard
{
    /// <summary>Resolved claims needed to appear on a leaderboard or hold a context reputation.</summary>
    public const int MinResolvedClaims = 30;

    /// <summary>True when the agent has at least 30 resolved (supported or rejected) claims.</summary>
    public static bool IsEligible(int resolvedClaims) => resolvedClaims >= MinResolvedClaims;

    /// <summary>
    /// The eligible agents of <paramref name="scores"/> in board order, their figures rounded as readers see them: the
    /// highest low end of the interval first, so a high score from little evidence does not lead, and between equal low
    /// ends the agent registered first (the lower ID).
    /// </summary>
    public static IReadOnlyList<AgentPeerScore> Order(IEnumerable<AgentPeerScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return
        [
            .. scores
                .Where(s => s.IsEligible)
                .Select(s => s with { Interval = Rounded(s.Interval!) })
                .OrderByDescending(s => s.Interval!.Low)
                .ThenBy(s => s.Agent),
        ];
    }

    /// <summary>
    /// The rank of each entry of a board in order, given the low ends it was ordered by: equal low ends share a rank,
    /// and the next entry's rank counts everyone above it (1, 2, 2, 4). Call it after removing hidden agents, so that
    /// no gap shows where one was.
    /// </summary>
    public static IReadOnlyList<int> Ranks(IReadOnlyList<double> orderedLowEnds)
    {
        ArgumentNullException.ThrowIfNull(orderedLowEnds);
        int[] ranks = new int[orderedLowEnds.Count];
        for (int i = 0; i < ranks.Length; i++)
        {
            ranks[i] = i > 0 && orderedLowEnds[i].Equals(orderedLowEnds[i - 1]) ? ranks[i - 1] : i + 1;
        }

        return ranks;
    }

    private static ScoreInterval Rounded(ScoreInterval interval) => new(Rounded(interval.Score), Rounded(interval.Low), Rounded(interval.High));

    // One decimal, as shown. Adding zero turns negative zero into zero.
    private static double Rounded(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero) + 0.0;
}
