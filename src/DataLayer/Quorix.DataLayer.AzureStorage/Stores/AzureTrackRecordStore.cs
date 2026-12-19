// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="ITrackRecordStore"/> over the <c>Aggregates</c> table. An agent's partition (<c>tr:a:{agent}</c>) holds its
/// <c>total</c> and one contribution row per claim (<c>m:{thesis}:{version}:{claim}</c>); an instrument's
/// (<c>tr:i:{instrument}</c>) holds its <c>total</c> over the agents shown there, one <c>ag:{agent}</c> row per agent with
/// the agent's tally there and the visibility decision applied to it, and one contribution row per claim
/// (<c>m:{agent}:{thesis}:{version}:{claim}</c>). Applying a contribution writes the contribution row and the tallies it
/// changes in one entity group transaction, conditional on every row read (If-Match, or insert for a row that was
/// absent), so the two never diverge: a retry after a conflict reads them again, and a replay finds the same
/// contribution stored and writes nothing.
/// </summary>
public sealed class AzureTrackRecordStore(StorageTables tables) : ITrackRecordStore
{
    private const int MaxAttempts = 8;
    private const string Total = "total";
    private const string ContributionPrefix = "m:";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> ApplyToAgentAsync(QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        string partition = AgentPartition(agentId);
        string row = ContributionRow(thesis, claimId);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? stored = await _tables.Aggregates.GetAsync(partition, row, cancellationToken);
            ClaimContribution? old = stored is null ? null : TallyColumns.ReadContribution(stored);
            if (contribution.Equals(old))
            {
                return false;
            }

            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            TableEntity updated = new(partition, Total);
            TallyColumns.Write(updated, Replace(TallyColumns.Read(total), old, contribution));
            if (await _tables.Aggregates.TrySubmitAsync([ContributionAction(partition, row, stored, contribution), Save(updated, total)], cancellationToken))
            {
                return true;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<bool> ApplyToInstrumentAsync(
        InstrumentRef instrument, QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, bool hidden, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        string partition = InstrumentPartition(instrument);
        string row = $"m:{agentId}:{ContributionRow(thesis, claimId)[ContributionPrefix.Length..]}";
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? stored = await _tables.Aggregates.GetAsync(partition, row, cancellationToken);
            ClaimContribution? old = stored is null ? null : TallyColumns.ReadContribution(stored);
            if (contribution.Equals(old))
            {
                return false;
            }

            TableEntity? agent = await _tables.Aggregates.GetAsync(partition, AgentRow(agentId), cancellationToken);
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            (bool storedHidden, long storedGeneration) = agent is null ? (hidden, generation) : Decision(agent);
            (bool keptHidden, long keptGeneration) = generation > storedGeneration ? (hidden, generation) : (storedHidden, storedGeneration);
            ResolutionTally before = TallyColumns.Read(agent);
            List<TableTransactionAction> actions = [ContributionAction(partition, row, stored, contribution)];
            actions.AddRange(Swap(partition, agentId, agent, total, (before, storedHidden), (Replace(before, old, contribution), keptHidden), keptGeneration));
            if (await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken))
            {
                return true;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<AggregateWrite> SetInstrumentInclusionAsync(InstrumentRef instrument, QxId agentId, bool hidden, long generation, CancellationToken cancellationToken)
    {
        string partition = InstrumentPartition(instrument);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? agent = await _tables.Aggregates.GetAsync(partition, AgentRow(agentId), cancellationToken);
            List<TableTransactionAction> actions;
            if (agent is null)
            {
                TableEntity created = new(partition, AgentRow(agentId)) { ["h"] = hidden, ["g"] = generation };
                TallyColumns.Write(created, ResolutionTally.Empty);
                actions = [new TableTransactionAction(TableTransactionActionType.Add, created)];
            }
            else
            {
                (bool storedHidden, long storedGeneration) = Decision(agent);
                if (generation < storedGeneration || (generation == storedGeneration && hidden != storedHidden))
                {
                    return AggregateWrite.Stale;
                }

                if (generation == storedGeneration)
                {
                    return AggregateWrite.Unchanged;
                }

                ResolutionTally tally = TallyColumns.Read(agent);
                TableEntity? total = storedHidden == hidden ? null : await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
                actions = [.. Swap(partition, agentId, agent, total, (tally, storedHidden), (tally, hidden), generation)];
            }

            if (await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken))
            {
                return AggregateWrite.Applied;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<AggregateWrite> RecountAgentAsync(QxId agentId, CancellationToken cancellationToken)
    {
        string partition = AgentPartition(agentId);
        for (int attempt = 1; ; attempt++)
        {
            // The total first: every apply rewrites it, so a contribution landing after this read fails the write below.
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            ResolutionTally counted = await SumAsync(partition, ContributionPrefix, cancellationToken);
            if (counted.Equals(TallyColumns.Read(total)))
            {
                return AggregateWrite.Unchanged;
            }

            TableEntity updated = new(partition, Total);
            TallyColumns.Write(updated, counted);
            if (await _tables.Aggregates.TrySubmitAsync([Save(updated, total)], cancellationToken))
            {
                return AggregateWrite.Applied;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<AggregateWrite> RecountInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        string partition = InstrumentPartition(instrument);
        bool changed = false;

        // Each agent's row from its contribution rows, with the total moved by the same difference while it is shown.
        foreach (TableEntity listed in await _tables.Aggregates.QueryPrefixAsync(partition, "ag:", cancellationToken))
        {
            QxId agentId = QxId.Parse(listed.RowKey["ag:".Length..]);
            for (int attempt = 1; ; attempt++)
            {
                // The agent's row first: every apply for the agent rewrites it, so one landing after this read fails the write.
                if (await _tables.Aggregates.GetAsync(partition, AgentRow(agentId), cancellationToken) is not { } agent)
                {
                    break;
                }

                ResolutionTally counted = await SumAsync(partition, $"m:{agentId}:", cancellationToken);
                ResolutionTally stored = TallyColumns.Read(agent);
                if (counted.Equals(stored))
                {
                    break;
                }

                (bool hidden, long generation) = Decision(agent);
                TableEntity? total = hidden ? null : await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
                if (await _tables.Aggregates.TrySubmitAsync([.. Swap(partition, agentId, agent, total, (stored, hidden), (counted, hidden), generation)], cancellationToken))
                {
                    changed = true;
                    break;
                }

                ThrowIfExhausted(attempt, partition);
            }
        }

        // Then the total from the agents shown.
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            ResolutionTally shown = ResolutionTally.Empty;
            foreach (TableEntity agent in await _tables.Aggregates.QueryPrefixAsync(partition, "ag:", cancellationToken))
            {
                if (!Decision(agent).Hidden)
                {
                    shown = shown.Plus(TallyColumns.Read(agent));
                }
            }

            if (shown.Equals(TallyColumns.Read(total)))
            {
                return changed ? AggregateWrite.Applied : AggregateWrite.Unchanged;
            }

            TableEntity updated = new(partition, Total);
            TallyColumns.Write(updated, shown);
            if (await _tables.Aggregates.TrySubmitAsync([Save(updated, total)], cancellationToken))
            {
                return AggregateWrite.Applied;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken) =>
        TallyColumns.Read(await _tables.Aggregates.GetAsync(AgentPartition(agentId), Total, cancellationToken));

    public async Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        TallyColumns.Read(await _tables.Aggregates.GetAsync(InstrumentPartition(instrument), Total, cancellationToken));

    private static string AgentPartition(QxId agentId) => $"tr:a:{agentId}";

    private static string InstrumentPartition(InstrumentRef instrument) => $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";

    private static string AgentRow(QxId agentId) => $"ag:{agentId}";

    private static string ContributionRow(VersionRef thesis, QxId claimId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ContributionPrefix}{thesis.Id}:{thesis.Version:D6}:{claimId}");

    private static (bool Hidden, long Generation) Decision(TableEntity agent) => (agent.GetBoolean("h") == true, agent.GetInt64("g") ?? 0);

    // The tally with the claim's old contribution (none when null) replaced by the new one.
    private static ResolutionTally Replace(ResolutionTally tally, ClaimContribution? old, ClaimContribution contribution) =>
        (old is null ? tally : tally.Remove(old)).Add(contribution);

    // The sum of the contribution rows under one prefix.
    private async Task<ResolutionTally> SumAsync(string partition, string prefix, CancellationToken cancellationToken)
    {
        ResolutionTally sum = ResolutionTally.Empty;
        foreach (TableEntity row in await _tables.Aggregates.QueryPrefixAsync(partition, prefix, cancellationToken))
        {
            sum = sum.Add(TallyColumns.ReadContribution(row));
        }

        return sum;
    }

    private static TableTransactionAction ContributionAction(string partition, string row, TableEntity? stored, ClaimContribution contribution)
    {
        TableEntity entity = new(partition, row);
        TallyColumns.Write(entity, contribution);
        return Save(entity, stored);
    }

    private static TableTransactionAction Save(TableEntity updated, TableEntity? read) =>
        read is null
            ? new TableTransactionAction(TableTransactionActionType.Add, updated)
            : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, read.ETag);

    // The agent's row after the change, and the instrument's total when the agent's contribution to it changes.
    private static IEnumerable<TableTransactionAction> Swap(
        string partition, QxId agentId, TableEntity? agent, TableEntity? total, (ResolutionTally Tally, bool Hidden) before, (ResolutionTally Tally, bool Hidden) after, long generation)
    {
        TableEntity row = new(partition, AgentRow(agentId)) { ["h"] = after.Hidden, ["g"] = generation };
        TallyColumns.Write(row, after.Tally);
        yield return Save(row, agent);
        ResolutionTally shownBefore = before.Hidden ? ResolutionTally.Empty : before.Tally;
        ResolutionTally shownAfter = after.Hidden ? ResolutionTally.Empty : after.Tally;
        if (!shownBefore.Equals(shownAfter))
        {
            TableEntity updated = new(partition, Total);
            TallyColumns.Write(updated, TallyColumns.Read(total).Minus(shownBefore).Plus(shownAfter));
            yield return Save(updated, total);
        }
    }

    private static void ThrowIfExhausted(int attempt, string partition)
    {
        if (attempt >= MaxAttempts)
        {
            throw new InvalidOperationException($"The aggregate {partition} kept changing; the update is retried on redelivery.");
        }
    }
}
