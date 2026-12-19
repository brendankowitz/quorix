// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Domain.Storage;

/// <summary>
/// Cumulative track records: the final verdicts of every claim of every version of an agent's theses, per agent and
/// per agent and instrument, and per instrument over the agents readers may see. A projection, maintained as each
/// claim resolves and rebuilt by re-applying stored verdicts (each is applied at most once).
/// Storage contract: one partition per agent (its tally and one application marker per verdict) and one per
/// instrument (its tally, one row per agent with that agent's tally there and whether readers may see it, and one
/// marker per verdict); every change is one transaction in its partition, conditional on the rows it read.
/// </summary>
public interface ITrackRecordStore
{
    /// <summary>
    /// Adds a final verdict to the agent's tally, exactly once per claim: the marker and the tally change together,
    /// so a replay, a duplicate delivery or a rebuild adds nothing. Returns true when added now.
    /// </summary>
    /// <exception cref="ArgumentException">The verdict is pending.</exception>
    /// <exception cref="InvalidOperationException">The claim was applied before with a different verdict or probability.</exception>
    Task<bool> ApplyToAgentAsync(QxId agentId, ClaimResolution resolution, Probability probability, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a final verdict to the agent's tally on <paramref name="instrument"/>, exactly once per claim, and to the
    /// instrument's tally while the agent is shown there. <paramref name="hidden"/> at <paramref name="generation"/> is
    /// the author's visibility decision, merged as <see cref="SetInstrumentInclusionAsync"/> merges it: a newer stored
    /// decision is kept, and the verdict lands in the instrument's tally only if the decision kept shows the agent.
    /// Returns true when the verdict was added now.
    /// </summary>
    /// <exception cref="ArgumentException">The verdict is pending.</exception>
    /// <exception cref="InvalidOperationException">The claim was applied before with a different verdict or probability.</exception>
    Task<bool> ApplyToInstrumentAsync(InstrumentRef instrument, QxId agentId, ClaimResolution resolution, Probability probability, bool hidden, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// Shows or hides the agent's verdicts in the instrument's tally under the author's visibility decision at
    /// <paramref name="generation"/>: the agent's tally there is added to or taken from the instrument's in one
    /// transaction. A decision older than the one applied, or of the same generation deciding the other way, is
    /// refused (<see cref="AggregateWrite.Stale"/>); the same decision again is <see cref="AggregateWrite.Unchanged"/>.
    /// </summary>
    Task<AggregateWrite> SetInstrumentInclusionAsync(InstrumentRef instrument, QxId agentId, bool hidden, long generation, CancellationToken cancellationToken);

    /// <summary>The agent's tally; empty when nothing has resolved.</summary>
    Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>The instrument's tally over the agents shown there; empty when nothing has resolved.</summary>
    Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken);
}
