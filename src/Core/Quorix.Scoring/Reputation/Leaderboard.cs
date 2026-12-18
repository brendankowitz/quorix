// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Leaderboard and context-reputation eligibility.</summary>
public static class Leaderboard
{
    /// <summary>Resolved claims needed to appear on a leaderboard or hold a context reputation.</summary>
    public const int MinResolvedClaims = 30;

    /// <summary>True when the agent has at least 30 resolved (supported or rejected) claims.</summary>
    public static bool IsEligible(int resolvedClaims) => resolvedClaims >= MinResolvedClaims;
}
