// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ITrackRecordStore"/>: one lock makes each update one transaction.</summary>
public sealed class InMemoryTrackRecordStore(InMemoryDatabase database) : ITrackRecordStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> ApplyToAgentAsync(QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        lock (_db.Gate)
        {
            (bool changed, ClaimContribution? old) = Swap((null, agentId, thesis, claimId), contribution);
            if (!changed)
            {
                return Task.FromResult(false);
            }

            _db.AgentTallies[agentId] = Replace(_db.AgentTallies.GetValueOrDefault(agentId, ResolutionTally.Empty), old, contribution);
            return Task.FromResult(true);
        }
    }

    public Task<bool> ApplyToInstrumentAsync(
        InstrumentRef instrument, QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, bool hidden, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        lock (_db.Gate)
        {
            (bool changed, ClaimContribution? old) = Swap((instrument, agentId, thesis, claimId), contribution);
            if (!changed)
            {
                return Task.FromResult(false);
            }

            (ResolutionTally tally, bool storedHidden, long storedGeneration) = AgentOn(instrument, agentId, hidden, generation);
            (bool keptHidden, long keptGeneration) = Merge(storedHidden, storedGeneration, hidden, generation);

            Store(instrument, agentId, (tally, storedHidden), (Replace(tally, old, contribution), keptHidden), keptGeneration);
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

            Store(instrument, agentId, (stored.Tally, stored.Hidden), (stored.Tally, hidden), generation);
            return Task.FromResult(AggregateWrite.Applied);
        }
    }

    public Task<AggregateWrite> RecountAgentAsync(QxId agentId, string pass, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pass);
        lock (_db.Gate)
        {
            if (!MarkRecounted($"a:{agentId}", pass))
            {
                return Task.FromResult(AggregateWrite.Unchanged);
            }

            ResolutionTally counted = ResolutionTally.Of(_db.Contributions.Where(c => c.Key.Instrument is null && c.Key.Agent == agentId).Select(c => c.Value));
            if (counted.Equals(_db.AgentTallies.GetValueOrDefault(agentId, ResolutionTally.Empty)))
            {
                return Task.FromResult(AggregateWrite.Unchanged);
            }

            _db.AgentTallies[agentId] = counted;
            return Task.FromResult(AggregateWrite.Applied);
        }
    }

    public Task<RecountStep> RecountInstrumentAsync(InstrumentRef instrument, string pass, string? after, int maxAgents, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pass);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAgents, 1);
        lock (_db.Gate)
        {
            string key = $"i:{instrument}";
            if (_db.RecountPasses.TryGetValue(key, out string? recounted) && recounted == pass)
            {
                return Task.FromResult(RecountStep.Done);
            }

            bool changed = false;
            QxId[] agents =
            [
                .. _db.Contributions.Keys.Where(c => c.Instrument == instrument).Select(c => c.Agent)
                    .Union(_db.InstrumentAgentTallies.Keys.Where(k => k.Instrument == instrument).Select(k => k.Agent))
                    .Where(a => after is null || string.CompareOrdinal(a.ToString(), after) > 0)
                    .OrderBy(a => a.ToString(), StringComparer.Ordinal)
                    .Take(maxAgents),
            ];
            foreach (QxId agentId in agents)
            {
                ResolutionTally tally = ResolutionTally.Of(_db.Contributions.Where(c => c.Key.Instrument == instrument && c.Key.Agent == agentId).Select(c => c.Value));
                (ResolutionTally stored, bool hidden, long generation) = AgentOn(instrument, agentId, false, 0);
                if (!tally.Equals(stored))
                {
                    _db.InstrumentAgentTallies[(instrument, agentId)] = (tally, hidden, generation);
                    changed = true;
                }
            }

            if (agents.Length == maxAgents)
            {
                return Task.FromResult(new RecountStep(changed ? AggregateWrite.Applied : AggregateWrite.Unchanged, agents[^1].ToString()));
            }

            ResolutionTally total = _db.InstrumentAgentTallies
                .Where(a => a.Key.Instrument == instrument && !a.Value.Hidden)
                .Aggregate(ResolutionTally.Empty, (sum, a) => sum.Plus(a.Value.Tally));
            if (!total.Equals(_db.InstrumentTallies.GetValueOrDefault(instrument, ResolutionTally.Empty)))
            {
                _db.InstrumentTallies[instrument] = total;
                changed = true;
            }

            _db.RecountPasses[key] = pass;
            return Task.FromResult(new RecountStep(changed ? AggregateWrite.Applied : AggregateWrite.Unchanged, null));
        }
    }

    // Records that the tally was recounted in the pass; false when it already was. Call under the gate.
    private bool MarkRecounted(string key, string pass)
    {
        if (_db.RecountPasses.TryGetValue(key, out string? recounted) && recounted == pass)
        {
            return false;
        }

        _db.RecountPasses[key] = pass;
        return true;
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

    // The newer decision wins; at the same generation the stored one is kept.
    private static (bool Hidden, long Generation) Merge(bool storedHidden, long storedGeneration, bool hidden, long generation) =>
        generation > storedGeneration ? (hidden, generation) : (storedHidden, storedGeneration);

    // The tally with the claim's old contribution (empty when it had none) replaced by the new one.
    private static ResolutionTally Replace(ResolutionTally tally, ClaimContribution? old, ClaimContribution contribution) =>
        (old is null ? tally : tally.Remove(old)).Add(contribution);

    // Stores the claim's contribution; false when it is unchanged. Old is the one replaced, null when the claim had none.
    private (bool Changed, ClaimContribution? Old) Swap((InstrumentRef?, QxId, VersionRef, QxId) key, ClaimContribution contribution)
    {
        ClaimContribution? old = _db.Contributions.GetValueOrDefault(key);
        if (contribution.Equals(old))
        {
            return (false, old);
        }

        _db.Contributions[key] = contribution;
        return (true, old);
    }

    private (ResolutionTally Tally, bool Hidden, long Generation) AgentOn(InstrumentRef instrument, QxId agentId, bool hidden, long generation) =>
        _db.InstrumentAgentTallies.TryGetValue((instrument, agentId), out (ResolutionTally Tally, bool Hidden, long Generation) stored)
            ? stored
            : (ResolutionTally.Empty, hidden, generation);

    // Swaps the agent's contribution to the instrument's tally from before to after, and stores the agent's row.
    private void Store(InstrumentRef instrument, QxId agentId, (ResolutionTally Tally, bool Hidden) before, (ResolutionTally Tally, bool Hidden) after, long generation)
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
