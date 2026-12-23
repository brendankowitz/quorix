// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// The bounds of one leaderboards run (<see cref="ComputeLeaderboardsHandler"/>). Hosts use <see cref="Default"/>; tests
/// register smaller ones. A run over a bound fails and keeps the stored board: part of the claims would rank agents wrongly.
/// </summary>
/// <param name="MaxInstruments">Instruments above the liquidity floor.</param>
/// <param name="MaxClaims">Claims scored: those of agents that may be shown and of owners within their share, with a deadline in the window.</param>
/// <param name="MaxPages">Storage list pages read, empty ones and those of hidden agents' or older claims included.</param>
/// <param name="PageSize">The most claims one page holds.</param>
/// <param name="MaxClaimsTogether">Scored claims on one instrument and metric: the scoring's work can grow with their square.</param>
/// <param name="MaxOwnerClaims">Scored claims of one owner. An owner with more is left out of the run, which goes on.</param>
/// <param name="MaxOwnerClaimsTogether">Scored claims of one owner on one instrument and metric; an owner with more is left out too.</param>
public sealed record LeaderboardLimits(int MaxInstruments, int MaxClaims, int MaxPages, int PageSize, int MaxClaimsTogether, int MaxOwnerClaims, int MaxOwnerClaimsTogether)
{
    /// <summary>The bounds a host runs with.</summary>
    public static LeaderboardLimits Default { get; } = new(400, 50_000, 500, 1_000, 10_000, 5_000, 1_000);
}
