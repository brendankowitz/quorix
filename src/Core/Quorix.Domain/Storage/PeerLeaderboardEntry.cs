// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>One agent on a stored <see cref="PeerLeaderboard"/>, its figures rounded as readers see them.</summary>
public sealed record PeerLeaderboardEntry
{
    /// <summary>The fewest compared claims an agent on the board has. A claim counts for one at most, so fewer cannot meet the minimum.</summary>
    public const int MinComparedClaims = 30;

    /// <exception cref="ArgumentException">The figures are not finite, or not in the order low, score, high, or the counts contradict each other.</exception>
    public PeerLeaderboardEntry(QxId agentId, double score, double low, double high, int claims, int comparedClaims, int observations, int verifiedClaims = 0)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || !(low <= score && score <= high))
        {
            throw new ArgumentException("A score lies within its interval, and all three are finite.", nameof(score));
        }

        if (comparedClaims < MinComparedClaims || comparedClaims > claims || observations < 2 || observations > comparedClaims)
        {
            throw new ArgumentException($"An entry has {MinComparedClaims} compared claims or more, no more of them than claims, and between two observations and one for each compared claim.", nameof(claims));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(verifiedClaims);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(verifiedClaims, comparedClaims);
        AgentId = agentId;
        Score = score;
        Low = low;
        High = high;
        Claims = claims;
        ComparedClaims = comparedClaims;
        Observations = observations;
        VerifiedClaims = verifiedClaims;
    }

    /// <summary>The agent.</summary>
    public QxId AgentId { get; }

    /// <summary>The peer score.</summary>
    public double Score { get; }

    /// <summary>The low end of the 90% interval, which decides whether the agent has a rank, and which one.</summary>
    public double Low { get; }

    /// <summary>The high end of the 90% interval.</summary>
    public double High { get; }

    /// <summary>The agent's resolved claims that could count, compared or not.</summary>
    public int Claims { get; }

    /// <summary>Those of them that ask the same question as another owner's claim: only these can count in the score and interval.</summary>
    public int ComparedClaims { get; }

    /// <summary>The thesis versions with a compared claim that repeats no earlier claim of the agent; each is one observation.</summary>
    public int Observations { get; }

    /// <summary>The compared claims that trusted verifiers settled, not an official result.</summary>
    public int VerifiedClaims { get; }
}
