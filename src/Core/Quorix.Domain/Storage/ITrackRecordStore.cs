// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// Cumulative track records: the weighted final verdicts of every claim of every version of an agent's theses, per
/// agent and per agent and instrument, and per instrument over the agents readers may see. A projection, maintained
/// as each claim resolves and rebuilt from the stored verdicts and from its own contribution rows.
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
    /// on every attempt (damaged data): recounting repairs them.</exception>
    Task<AggregateWrite> SetInstrumentInclusionAsync(InstrumentRef instrument, QxId agentId, bool hidden, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// Recomputes the agent's tally from its contribution rows (the rebuild path) and stores it if it differs, under
    /// the version read, whatever the stored tally held (a missing or damaged one included). Reads every contribution
    /// row of the agent, once per rebuild pass: the tally records <paramref name="pass"/>, and a second recount in the
    /// same pass returns <see cref="AggregateWrite.Unchanged"/> without reading the rows (applies keep the tally equal
    /// to its rows meanwhile). Returns <see cref="AggregateWrite.Applied"/> when it corrected the tally.
    /// </summary>
    Task<AggregateWrite> RecountAgentAsync(QxId agentId, string pass, CancellationToken cancellationToken);

    /// <summary>
    /// Recomputes each agent's tally on the instrument from its contribution rows, then the instrument's tally from the
    /// agents shown there (the rebuild path), storing what differs under the versions read, whatever the stored tallies
    /// held (a missing or damaged total included). Reads every contribution row on the instrument, once per rebuild
    /// pass, as <see cref="RecountAgentAsync"/> does. Returns <see cref="AggregateWrite.Applied"/> when it corrected anything.
    /// </summary>
    Task<AggregateWrite> RecountInstrumentAsync(InstrumentRef instrument, string pass, CancellationToken cancellationToken);

    /// <summary>The agent's tally; empty when nothing has resolved.</summary>
    Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>The instrument's tally over the agents shown there; empty when nothing has resolved.</summary>
    Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken);
}
