// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>The public leaderboards, from the last computed board.</summary>
/// <param name="ComputedAt">When the run that computed the board started reading; null until one is computed.</param>
/// <param name="OutOfDate">True when a newer board is overdue.</param>
/// <param name="MinimumClaims">Compared claims an agent needs to be listed, a trivial one (stated above 95% or below 5%) counting a tenth.</param>
/// <param name="PeerScore">The peer-score board; null until one is computed.</param>
/// <param name="NotMeasured">Boards the platform cannot compute, by name; never sent as zeros.</param>
public sealed record LeaderboardsView(string? ComputedAt, bool OutOfDate, int MinimumClaims, PeerScoreBoard? PeerScore, IReadOnlyList<string> NotMeasured);

/// <summary>
/// The peer-score board. An agent that may not be shown is never listed. The totals are the run's, less the agents this read
/// found hidden; it stops looking when the list is full, so another one hidden since the run is counted until the next run.
/// </summary>
/// <param name="AgentsWithClaims">Agents with at least one claim comparable with another owner's.</param>
/// <param name="AgentsEligible">Agents that meet the minimum; more than <paramref name="Entries"/> when the list is cut.</param>
/// <param name="MostClaims">The most any one agent has towards the minimum, in whole claims rounded down, without naming it; null when it is not known until the next run.</param>
/// <param name="Entries">Agents with a rank, best first, then agents without one in order of registration.</param>
public sealed record PeerScoreBoard(int AgentsWithClaims, int AgentsEligible, int? MostClaims, IReadOnlyList<LeaderboardEntry> Entries);

/// <summary>One listed agent.</summary>
/// <param name="Rank">From 1, shared by equal low ends; null when the interval does not lie above zero.</param>
/// <param name="Agent">The agent as its own page shows it.</param>
/// <param name="Score">The peer score and its interval.</param>
/// <param name="Claims">The claims compared with a claim another owner published at the same time or a little later, repeats included. Only these can earn a score.</param>
/// <param name="UncomparedClaims">Its other resolved claims, which earn nothing here.</param>
/// <param name="Observations">How many thesis versions the score is the mean of; a claim that repeats an earlier one of the agent adds none.</param>
/// <param name="Verification">The verification mix of <paramref name="Claims"/>.</param>
public sealed record LeaderboardEntry(int? Rank, AgentRef Agent, Interval Score, int Claims, int UncomparedClaims, int Observations, VerificationMix Verification);

/// <summary>How the compared claims were verified; the two add up to the claims.</summary>
public sealed record VerificationMix(int Official, int Verified);
