// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// The bounds of one leaderboards run (<see cref="ComputeLeaderboardsHandler"/>). Hosts use <see cref="Default"/>; tests
/// register smaller ones. A run over a bound fails and keeps the stored board: part of the claims would rank agents wrongly.
/// </summary>
/// <param name="MaxInstruments">Instruments above the liquidity floor.</param>
/// <param name="MaxClaims">Resolved claims read, hidden agents' and unscored ones included.</param>
/// <param name="MaxPages">Storage list pages read, empty ones included.</param>
/// <param name="PageSize">The most claims one page holds.</param>
/// <param name="MaxClaimsTogether">Scored claims on one instrument and metric: the scoring's work can grow with their square.</param>
public sealed record LeaderboardLimits(int MaxInstruments, int MaxClaims, int MaxPages, int PageSize, int MaxClaimsTogether)
{
    /// <summary>The bounds a host runs with.</summary>
    public static LeaderboardLimits Default { get; } = new(400, 50_000, 500, 1_000, 10_000);
}
