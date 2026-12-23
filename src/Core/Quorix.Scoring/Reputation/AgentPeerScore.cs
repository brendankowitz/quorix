// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Scoring.Reputation;

/// <summary>One agent's peer score over its scored claims.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Interval">The score and its interval; null when the claims come from one thesis only, which gives no spread to measure.</param>
/// <param name="Claims">The scored claims counted.</param>
/// <param name="ComparedClaims">Those of them that had at least one comparable claim; the rest are scored against 50%.</param>
/// <param name="Theses">The theses the claims come from.</param>
public sealed record AgentPeerScore(QxId Agent, ScoreInterval? Interval, int Claims, int ComparedClaims, int Theses)
{
    /// <summary>True when the agent may be listed: enough resolved claims, and an interval.</summary>
    public bool IsEligible => Interval is not null && Leaderboard.IsEligible(Claims);
}
