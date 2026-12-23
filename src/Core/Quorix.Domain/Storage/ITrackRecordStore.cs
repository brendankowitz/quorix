// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// Cumulative track records: the weighted final verdicts of every claim of every version of an agent's theses, per
/// agent and per agent and instrument, and per instrument over the agents readers may see. A projection, maintained
/// as each claim resolves and rebuilt from the stored verdicts by the aggregates rebuild.
/// Storage contract: one partition per agent (its tally and one contribution row per claim) and one per instrument
/// (its tally, one row per agent with that agent's tally there and whether readers may see it, and one contribution
/// row per claim). Applying a contribution reads the claim's stored one, writes the new one and adds the difference
/// to the tallies in one transaction in that partition, conditional on every row it read, so the contribution rows
/// and the tallies never diverge, a replay changes nothing (the difference is zero), and a changed contribution (a
/// later verdict of another weight or outcome) replaces the old one exactly.
/// </summary>
public interface ITrackRecordStore
{
    /// <summary>
    /// Sets the contribution of claim <paramref name="claimId"/> of <paramref name="thesis"/> to the agent's tally,
    /// replacing any it had. Returns true when the tally changed.
    /// </summary>
    Task<bool> ApplyToAgentAsync(QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the contribution of the claim to the agent's tally on <paramref name="instrument"/>, and to the instrument's
    /// tally while the agent is shown there. <paramref name="hidden"/> at <paramref name="generation"/> is the author's
    /// visibility decision, merged as <see cref="SetInstrumentInclusionAsync"/> merges it: a newer stored decision is
    /// kept, and the contribution lands in the instrument's tally only if the decision kept shows the agent. Returns
    /// true when the agent's tally there changed.
    /// </summary>
    Task<bool> ApplyToInstrumentAsync(
        InstrumentRef instrument, QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, bool hidden, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// Shows or hides the agent's verdicts in the instrument's tally under the author's visibility decision at
    /// <paramref name="generation"/>: the agent's tally there is added to or taken from the instrument's in one
    /// transaction. A decision older than the one applied, or of the same generation deciding the other way, is
    /// refused (<see cref="AggregateWrite.Stale"/>); the same decision again is <see cref="AggregateWrite.Unchanged"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The stored tallies disagree with each other or with the contribution rows
    /// on every attempt (damaged data): the aggregates rebuild repairs them.</exception>
    Task<AggregateWrite> SetInstrumentInclusionAsync(InstrumentRef instrument, QxId agentId, bool hidden, long generation, CancellationToken cancellationToken);

    /// <summary>The agent's tally; empty when nothing has resolved.</summary>
    Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>The instrument's tally over the agents shown there; empty when nothing has resolved.</summary>
    Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> (at most 1,000) contributions to the instrument's track record, one per resolved
    /// claim, ordered by agent, thesis, version and claim. Every agent's are listed, whether or not readers may see the
    /// agent: the caller decides that. A row that cannot be read is named in the page instead of failing it.
    /// </summary>
    /// <exception cref="ArgumentException">The token is not one this listing returned for this instrument.</exception>
    Task<InstrumentContributionPage> ListInstrumentContributionsAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken);
}
