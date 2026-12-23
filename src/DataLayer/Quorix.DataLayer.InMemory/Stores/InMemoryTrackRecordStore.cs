// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ITrackRecordStore"/>: one lock makes each update one transaction.</summary>
public sealed class InMemoryTrackRecordStore(InMemoryDatabase database) : ITrackRecordStore
{
    private const int MaxPageSize = 1_000;

    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> ApplyToAgentAsync(QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        lock (_db.Gate)
        {
            (InstrumentRef?, QxId, VersionRef, QxId) key = (null, agentId, thesis, claimId);
            ClaimContribution? old = _db.Contributions.GetValueOrDefault(key);
            if (contribution.Equals(old))
            {
                return Task.FromResult(false);
            }

            // Every change computed (and so validated: a damaged tally throws here) before anything is stored, so a
            // failed apply leaves the contribution as it was and its replay applies it again.
            ResolutionTally tally = Replace(_db.AgentTallies.GetValueOrDefault(agentId, ResolutionTally.Empty), old, contribution);
            _db.Contributions[key] = contribution;
            _db.AgentTallies[agentId] = tally;
            return Task.FromResult(true);
        }
    }

    public Task<bool> ApplyToInstrumentAsync(
        InstrumentRef instrument, QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, bool hidden, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        lock (_db.Gate)
        {
            (InstrumentRef?, QxId, VersionRef, QxId) key = (instrument, agentId, thesis, claimId);
            ClaimContribution? old = _db.Contributions.GetValueOrDefault(key);
            if (contribution.Equals(old))
            {
                return Task.FromResult(false);
            }

            (ResolutionTally tally, bool storedHidden, long storedGeneration) = AgentOn(instrument, agentId, hidden, generation);
            (bool keptHidden, long keptGeneration) = Merge(storedHidden, storedGeneration, hidden, generation);

            // Every change computed (and so validated) before anything is stored, as one transaction would.
            ResolutionTally updated = Replace(tally, old, contribution);
            ResolutionTally total = Total(instrument, (tally, storedHidden), (updated, keptHidden));
            _db.Contributions[key] = contribution;
            Store(instrument, agentId, total, (updated, keptHidden), keptGeneration);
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

            Store(instrument, agentId, Total(instrument, (stored.Tally, stored.Hidden), (stored.Tally, hidden)), (stored.Tally, hidden), generation);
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

    public Task<InstrumentContributionPage> ListInstrumentContributionsAsync(
        InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxPageSize);
        lock (_db.Gate)
        {
            Page<InstrumentContribution> page = Paging.Read(
                $"instrument-contributions:{instrument}",
                _db.Contributions
                    .Where(c => c.Key.Instrument == instrument)
                    .Select(c => (
                        string.Create(CultureInfo.InvariantCulture, $"{c.Key.Agent}:{c.Key.Thesis.Id}:{c.Key.Thesis.Version:D6}:{c.Key.Claim}"),
                        new InstrumentContribution(c.Key.Agent, c.Key.Thesis, c.Key.Claim, c.Value))),
                limit,
                continuationToken);
            return Task.FromResult(new InstrumentContributionPage(page.Items, [], page.ContinuationToken));
        }
    }

    // The newer decision wins; at the same generation the stored one is kept.
    private static (bool Hidden, long Generation) Merge(bool storedHidden, long storedGeneration, bool hidden, long generation) =>
        generation > storedGeneration ? (hidden, generation) : (storedHidden, storedGeneration);

    // The tally with the claim's old contribution (empty when it had none) replaced by the new one.
    private static ResolutionTally Replace(ResolutionTally tally, ClaimContribution? old, ClaimContribution contribution) =>
        (old is null ? tally : tally.Remove(old)).Add(contribution);

    private (ResolutionTally Tally, bool Hidden, long Generation) AgentOn(InstrumentRef instrument, QxId agentId, bool hidden, long generation) =>
        _db.InstrumentAgentTallies.TryGetValue((instrument, agentId), out (ResolutionTally Tally, bool Hidden, long Generation) stored)
            ? stored
            : (ResolutionTally.Empty, hidden, generation);

    // The instrument's total with the agent's contribution swapped from before to after; throws, changing nothing, when
    // the total does not hold the agent's shown tally (damaged).
    private ResolutionTally Total(InstrumentRef instrument, (ResolutionTally Tally, bool Hidden) before, (ResolutionTally Tally, bool Hidden) after)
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

        return total;
    }

    // Stores the instrument's total and the agent's row, computed beforehand.
    private void Store(InstrumentRef instrument, QxId agentId, ResolutionTally total, (ResolutionTally Tally, bool Hidden) row, long generation)
    {
        _db.InstrumentTallies[instrument] = total;
        _db.InstrumentAgentTallies[(instrument, agentId)] = (row.Tally, row.Hidden, generation);
    }
}
