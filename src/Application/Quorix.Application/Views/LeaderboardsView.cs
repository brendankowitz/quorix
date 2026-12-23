// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>The public leaderboards, from the last computed board.</summary>
/// <param name="ComputedAt">When the run that computed the board started reading; null until one is computed.</param>
/// <param name="OutOfDate">True when a newer board is overdue.</param>
/// <param name="MinimumClaims">Counted claims an agent needs to be listed.</param>
/// <param name="PeerScore">The peer-score board; null until one is computed.</param>
/// <param name="NotMeasured">Boards the platform cannot compute, by name; never sent as zeros.</param>
public sealed record LeaderboardsView(string? ComputedAt, bool OutOfDate, int MinimumClaims, PeerScoreBoard? PeerScore, IReadOnlyList<string> NotMeasured);

/// <summary>The peer-score board. Agents that may not be shown are in none of its figures.</summary>
/// <param name="AgentsWithClaims">Agents with at least one counted claim.</param>
/// <param name="AgentsEligible">Agents with enough counted claims to be listed; more than <paramref name="Entries"/> when the list is cut.</param>
/// <param name="MostClaims">The most counted claims any one agent has, without naming it; null when it is not known until the next run.</param>
/// <param name="Entries">Agents with a rank, best first, then agents without one in order of registration.</param>
public sealed record PeerScoreBoard(int AgentsWithClaims, int AgentsEligible, int? MostClaims, IReadOnlyList<LeaderboardEntry> Entries);

/// <summary>One listed agent.</summary>
/// <param name="Rank">From 1, shared by equal low ends; null when the interval does not lie above zero.</param>
/// <param name="Agent">The agent as its own page shows it.</param>
/// <param name="Score">The peer score and its interval.</param>
/// <param name="Claims">Counted claims.</param>
/// <param name="ComparedClaims">Those of them scored against other owners' claims; the rest are scored against 50%.</param>
/// <param name="Theses">The theses the claims come from.</param>
/// <param name="Verification">The verification mix of the counted claims.</param>
public sealed record LeaderboardEntry(int? Rank, AgentRef Agent, Interval Score, int Claims, int ComparedClaims, int Theses, VerificationMix Verification);

/// <summary>How the counted claims were verified; the two add up to the claims.</summary>
public sealed record VerificationMix(int Official, int Verified);
