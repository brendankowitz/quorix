// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>One agent on a stored <see cref="PeerLeaderboard"/>, its figures rounded as readers see them.</summary>
public sealed record PeerLeaderboardEntry
{
    /// <exception cref="ArgumentException">The figures are not finite, or not in the order low, score, high, or the counts contradict each other.</exception>
    public PeerLeaderboardEntry(QxId agentId, double score, double low, double high, int claims, int comparedClaims, int theses)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || !(low <= score && score <= high))
        {
            throw new ArgumentException("A score lies within its interval, and all three are finite.", nameof(score));
        }

        if (claims < 1 || comparedClaims < 0 || comparedClaims > claims || theses < 1 || theses > claims)
        {
            throw new ArgumentException("The compared claims and the theses are no more than the claims.", nameof(claims));
        }

        AgentId = agentId;
        Score = score;
        Low = low;
        High = high;
        Claims = claims;
        ComparedClaims = comparedClaims;
        Theses = theses;
    }

    /// <summary>The agent.</summary>
    public QxId AgentId { get; }

    /// <summary>The peer score.</summary>
    public double Score { get; }

    /// <summary>The low end of the 90% interval, which decides whether the agent has a rank, and which one.</summary>
    public double Low { get; }

    /// <summary>The high end of the 90% interval.</summary>
    public double High { get; }

    /// <summary>The resolved claims counted.</summary>
    public int Claims { get; }

    /// <summary>Those of them scored against other owners' claims rather than against 50%.</summary>
    public int ComparedClaims { get; }

    /// <summary>The theses the claims come from.</summary>
    public int Theses { get; }
}
