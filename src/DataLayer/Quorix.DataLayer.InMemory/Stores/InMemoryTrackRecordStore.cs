// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ITrackRecordStore"/>: one lock makes each update one transaction.</summary>
public sealed class InMemoryTrackRecordStore(InMemoryDatabase database) : ITrackRecordStore
{
    private const string AgentTally = "a";
    private const string InstrumentTally = "i";

    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> ApplyToAgentAsync(QxId agentId, ClaimResolution resolution, Probability probability, CancellationToken cancellationToken)
    {
        RequireFinal(resolution);
        lock (_db.Gate)
        {
            if (!Mark(AgentTally, agentId, resolution, probability))
            {
                return Task.FromResult(false);
            }

            _db.AgentTallies[agentId] = _db.AgentTallies.GetValueOrDefault(agentId, ResolutionTally.Empty).Add(resolution.Verdict, probability);
            return Task.FromResult(true);
        }
    }

    public Task<bool> ApplyToInstrumentAsync(InstrumentRef instrument, QxId agentId, ClaimResolution resolution, Probability probability, bool hidden, long generation, CancellationToken cancellationToken)
    {
        RequireFinal(resolution);
        lock (_db.Gate)
        {
            if (!Mark(InstrumentTally, agentId, resolution, probability))
            {
                return Task.FromResult(false);
            }

            (ResolutionTally tally, bool storedHidden, long storedGeneration) = AgentOn(instrument, agentId, hidden, generation);
            (bool keptHidden, long keptGeneration) = Merge(storedHidden, storedGeneration, hidden, generation);
            Replace(instrument, agentId, (tally, storedHidden), (tally.Add(resolution.Verdict, probability), keptHidden), keptGeneration);
            return Task.FromResult(true);
        }
    }

    public Task<AggregateWrite> SetInstrumentInclusionAsync(InstrumentRef instrument, QxId agentId, bool hidden, long generation, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.InstrumentAgentTallies.TryGetValue((instrument, agentId), out (ResolutionTally Tally, bool Hidden, long Generation) stored))
            {
                _db.InstrumentAgentTallies[(instrument, agentId)] = (ResolutionTally.Empty, hidden, generation);
                return Task.FromResult(AggregateWrite.Applied);
            }

            if (generation < stored.Generation || (generation == stored.Generation && hidden != stored.Hidden))
            {
                return Task.FromResult(AggregateWrite.Stale);
            }

            if (generation == stored.Generation)
            {
                return Task.FromResult(AggregateWrite.Unchanged);
            }

            Replace(instrument, agentId, (stored.Tally, stored.Hidden), (stored.Tally, hidden), generation);
            return Task.FromResult(AggregateWrite.Applied);
        }
    }

    public Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.AgentTallies.GetValueOrDefault(agentId, ResolutionTally.Empty));
        }
    }

    public Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.InstrumentTallies.GetValueOrDefault(instrument, ResolutionTally.Empty));
        }
    }

    private static void RequireFinal(ClaimResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; apply only final verdicts.", nameof(resolution));
        }
    }

    // The newer decision wins; at the same generation the stored one is kept.
    private static (bool Hidden, long Generation) Merge(bool storedHidden, long storedGeneration, bool hidden, long generation) =>
        generation > storedGeneration ? (hidden, generation) : (storedHidden, storedGeneration);

    // Records the verdict as applied to one tally; false when it already was. Throws when the claim was applied with other details.
    private bool Mark(string tally, QxId agentId, ClaimResolution resolution, Probability probability)
    {
        (string, QxId, VersionRef, QxId) key = (tally, agentId, resolution.Thesis, resolution.ClaimId);
        if (_db.AppliedVerdicts.TryGetValue(key, out (Verdict Verdict, Probability Probability) applied))
        {
            return applied == (resolution.Verdict, probability)
                ? false
                : throw new InvalidOperationException($"Claim {resolution.ClaimId} of {resolution.Thesis} was applied with verdict {applied.Verdict} at {applied.Probability.BasisPoints} bps; a verdict is final.");
        }

        _db.AppliedVerdicts[key] = (resolution.Verdict, probability);
        return true;
    }

    private (ResolutionTally Tally, bool Hidden, long Generation) AgentOn(InstrumentRef instrument, QxId agentId, bool hidden, long generation) =>
        _db.InstrumentAgentTallies.TryGetValue((instrument, agentId), out (ResolutionTally Tally, bool Hidden, long Generation) stored)
            ? stored
            : (ResolutionTally.Empty, hidden, generation);

    // Swaps the agent's contribution to the instrument's tally from before to after, and stores the agent's row.
    private void Replace(InstrumentRef instrument, QxId agentId, (ResolutionTally Tally, bool Hidden) before, (ResolutionTally Tally, bool Hidden) after, long generation)
    {
        ResolutionTally total = _db.InstrumentTallies.GetValueOrDefault(instrument, ResolutionTally.Empty);
        if (!before.Hidden)
        {
            total = total.Minus(before.Tally);
        }

        if (!after.Hidden)
        {
            total = total.Plus(after.Tally);
        }

        _db.InstrumentTallies[instrument] = total;
        _db.InstrumentAgentTallies[(instrument, agentId)] = (after.Tally, after.Hidden, generation);
    }
}
