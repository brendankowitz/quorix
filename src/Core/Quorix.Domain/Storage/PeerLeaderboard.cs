// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Domain.Storage;

/// <summary>
/// The peer-score board as one run of the leaderboards job computed it: a snapshot of public figures, replaced whole.
/// It holds more agents than are shown, because an agent hidden since the run is left out when the board is read.
/// </summary>
public sealed record PeerLeaderboard
{
    /// <summary>The most entries a board stores.</summary>
    public const int MaxEntries = 60;

    /// <summary>The most agents <see cref="MostClaims"/> names.</summary>
    public const int MaxMostClaims = 10;

    /// <exception cref="ArgumentException">There are too many entries, an agent is listed twice, a list is out of order, the lists disagree, or the totals contradict the lists.</exception>
    public PeerLeaderboard(
        DateTimeOffset computedAt, int agentsWithClaims, int agentsEligible, ImmutableArray<PeerLeaderboardEntry> entries, ImmutableArray<AgentClaimCount> mostClaims)
    {
        if (entries.IsDefault || entries.Length > MaxEntries)
        {
            throw new ArgumentException($"A board stores at most {MaxEntries} entries.", nameof(entries));
        }

        if (mostClaims.IsDefault || mostClaims.Length > MaxMostClaims)
        {
            throw new ArgumentException($"A board names at most {MaxMostClaims} agents by their claims.", nameof(mostClaims));
        }

        if (entries.DistinctBy(e => e.AgentId).Count() != entries.Length)
        {
            throw new ArgumentException("A board lists an agent once.", nameof(entries));
        }

        // An entry out of place would take the rank from those after it.
        if (!entries.SequenceEqual(entries.OrderByDescending(e => Math.Max(e.Low, 0)).ThenBy(e => e.AgentId)))
        {
            throw new ArgumentException("A board lists the entries whose low end is above zero first, by low end, then the others by agent ID.", nameof(entries));
        }

        if (mostClaims.DistinctBy(c => c.AgentId).Count() != mostClaims.Length)
        {
            throw new ArgumentException("A board names an agent once by its claims.", nameof(mostClaims));
        }

        if (mostClaims.Zip(mostClaims.Skip(1)).Any(pair => pair.First.Claims < pair.Second.Claims))
        {
            throw new ArgumentException("A board names the agents with the most claims first.", nameof(mostClaims));
        }

        if (mostClaims.Any(c => !c.Eligible && entries.Any(e => e.AgentId == c.AgentId)))
        {
            throw new ArgumentException("An agent with an entry is eligible.", nameof(mostClaims));
        }

        int eligibleNamed = entries.Select(e => e.AgentId).Union(mostClaims.Where(c => c.Eligible).Select(c => c.AgentId)).Count();
        if (agentsEligible < eligibleNamed || agentsWithClaims < agentsEligible || agentsWithClaims - agentsEligible < mostClaims.Count(c => !c.Eligible))
        {
            throw new ArgumentException("The totals count every agent listed.", nameof(agentsEligible));
        }

        ComputedAt = computedAt;
        AgentsWithClaims = agentsWithClaims;
        AgentsEligible = agentsEligible;
        Entries = entries;
        MostClaims = mostClaims;
    }

    /// <summary>When the run that computed the board started reading.</summary>
    public DateTimeOffset ComputedAt { get; }

    /// <summary>Agents readers may see with at least one claim that asks the same question as another owner's.</summary>
    public int AgentsWithClaims { get; }

    /// <summary>Those of them that met the minimum, listed or not.</summary>
    public int AgentsEligible { get; }

    /// <summary>The first eligible agents, in board order: those with a rank, then those without.</summary>
    public ImmutableArray<PeerLeaderboardEntry> Entries { get; }

    /// <summary>
    /// The agents whose compared claims count for most, most first, eligible or not: how close the platform is to a first entry.
    /// Several, so that the figure shown can still leave out an agent hidden since the run.
    /// </summary>
    public ImmutableArray<AgentClaimCount> MostClaims { get; }
}
