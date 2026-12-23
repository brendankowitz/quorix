// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>An agent and what its compared claims count towards a leaderboard's minimum, in whole claims rounded down: a trivial claim counts a tenth.</summary>
public sealed record AgentClaimCount
{
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="claims"/> is negative.</exception>
    public AgentClaimCount(QxId agentId, int claims, bool eligible)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(claims);
        AgentId = agentId;
        Claims = claims;
        Eligible = eligible;
    }

    /// <summary>The agent.</summary>
    public QxId AgentId { get; }

    /// <summary>What its compared claims count for.</summary>
    public int Claims { get; }

    /// <summary>
    /// Whether it met the minimum, and so is one of <see cref="PeerLeaderboard.AgentsEligible"/>: the entries do not tell for
    /// an agent beyond the ones stored.
    /// </summary>
    public bool Eligible { get; }
}
