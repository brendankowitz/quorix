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

    // On a total: the rebuild pass that last recounted it.
    private const string PassColumn = "rp";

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
            if (TryReplace(TallyColumns.Read(total), old, contribution) is { } replaced)
            {
                TableEntity updated = Marked(new(partition, Total), total);
                TallyColumns.Write(updated, replaced);
                if (await _tables.Aggregates.TrySubmitAsync([ContributionAction(partition, row, stored, contribution), Save(updated, total)], cancellationToken))
                {
                    return true;
                }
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

            // The three rows are separate reads, so a concurrent apply or ban can land between them: a snapshot whose
            // arithmetic does not hold is read again, like a failed transaction.
            if (TryReplace(before, old, contribution) is { } after
                && TrySwap(partition, agentId, agent, total, (before, storedHidden), (after, keptHidden), keptGeneration) is { } swap)
            {
                if (await _tables.Aggregates.TrySubmitAsync([ContributionAction(partition, row, stored, contribution), .. swap], cancellationToken))
                {
                    return true;
                }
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
                actions = TrySwap(partition, agentId, agent, total, (tally, storedHidden), (tally, hidden), generation) ?? [];
            }

            if (actions.Count > 0 && await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken))
            {
                return AggregateWrite.Applied;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<AggregateWrite> RecountAgentAsync(QxId agentId, string pass, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pass);
        string partition = AgentPartition(agentId);
        for (int attempt = 1; ; attempt++)
        {
            // The total first: every apply rewrites it, so a contribution landing after this read fails the write below.
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            if (total?.GetString(PassColumn) == pass)
            {
                return AggregateWrite.Unchanged;
            }

            // A total that is not a valid tally is a mismatch, replaced like any other; a malformed contribution row (the
            // source) still fails the recount.
            ResolutionTally counted = await SumAsync(partition, ContributionPrefix, cancellationToken);
            bool corrected = !counted.Equals(TallyColumns.TryRead(total));
            TableEntity updated = new(partition, Total) { [PassColumn] = pass };
            TallyColumns.Write(updated, counted);
            if (await _tables.Aggregates.TrySubmitAsync([Save(updated, total)], cancellationToken))
            {
                return corrected ? AggregateWrite.Applied : AggregateWrite.Unchanged;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<RecountStep> RecountInstrumentAsync(InstrumentRef instrument, string pass, string? after, int maxAgents, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pass);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAgents, 1);
        string partition = InstrumentPartition(instrument);
        if ((await _tables.Aggregates.GetAsync(partition, Total, cancellationToken))?.GetString(PassColumn) == pass)
        {
            return RecountStep.Done;
        }

        bool changed = false;

        // Each agent's row from its contribution rows alone, whatever the total holds (it may be missing or damaged):
        // the total is recomputed from the agents' rows once every agent is done, not moved by differences.
        List<QxId> agents = await NextAgentsAsync(partition, after, maxAgents, cancellationToken);
        foreach (QxId agentId in agents)
        {
            for (int attempt = 1; ; attempt++)
            {
                // The agent's row first: every apply for the agent rewrites it (or adds it), so one landing after this
                // read fails the write.
                TableEntity? agent = await _tables.Aggregates.GetAsync(partition, AgentRow(agentId), cancellationToken);
                ResolutionTally counted = await SumAsync(partition, $"m:{agentId}:", cancellationToken);
                if (counted.Equals(TallyColumns.TryRead(agent)))
                {
                    break;
                }

                // A lost row comes back shown at generation 0, the oldest decision: the next reconciliation of any of the
                // agent's theses there applies its standing over it.
                (bool hidden, long generation) = agent is null ? (false, 0L) : Decision(agent);
                TableEntity row = new(partition, AgentRow(agentId)) { ["h"] = hidden, ["g"] = generation };
                TallyColumns.Write(row, counted);
                if (await _tables.Aggregates.TrySubmitAsync([Save(row, agent)], cancellationToken))
                {
                    changed = true;
                    break;
                }

                ThrowIfExhausted(attempt, partition);
            }
        }

        if (agents.Count == maxAgents)
        {
            return new RecountStep(changed ? AggregateWrite.Applied : AggregateWrite.Unchanged, agents[^1].ToString());
        }

        // Then the total from the agents shown, one row per agent. The total is read first: every apply or inclusion
        // change that moves a shown agent's row rewrites the total too, so one landing after this read fails the write.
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

            changed |= !shown.Equals(TallyColumns.TryRead(total));
            TableEntity updated = new(partition, Total) { [PassColumn] = pass };
            TallyColumns.Write(updated, shown);
            if (await _tables.Aggregates.TrySubmitAsync([Save(updated, total)], cancellationToken))
            {
                return new RecountStep(changed ? AggregateWrite.Applied : AggregateWrite.Unchanged, null);
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    // The first max agents on the instrument after the given one, in ordinal order: those with an agent row, merged with
    // those with a contribution row, found one key range read each (a contribution row's key starts with its agent, so
    // the next agent is the first row past every key of the previous one), never by reading every contribution.
    private async Task<List<QxId>> NextAgentsAsync(string partition, string? after, int max, CancellationToken cancellationToken)
    {
        // ';' sorts right after ':', so "x:{id};" is past every key under "x:{id}:" and "x:{id}" itself.
        string Past(string prefix) => after is null ? prefix : $"{prefix}{after};";
        SortedSet<string> found = new(StringComparer.Ordinal);
        foreach (TableEntity row in await _tables.Aggregates.TakeRangeAsync(partition, Past("ag:"), "ag;", max, cancellationToken))
        {
            found.Add(row.RowKey["ag:".Length..]);
        }

        string from = Past(ContributionPrefix);
        while (true)
        {
            List<TableEntity> next = await _tables.Aggregates.TakeRangeAsync(partition, from, "m;", 1, cancellationToken);
            if (next.Count == 0)
            {
                break;
            }

            string agent = next[0].RowKey[ContributionPrefix.Length..].Split(':')[0];
            if (found.Count >= max && string.CompareOrdinal(agent, found.Max) > 0)
            {
                break;
            }

            // Kept to the first max, so the walk stops at most max agents past where it started.
            found.Add(agent);
            if (found.Count > max)
            {
                found.Remove(found.Max!);
            }

            from = $"{ContributionPrefix}{agent};";
        }

        return [.. found.Select(QxId.Parse)];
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

    // The tally with the claim's old contribution (none when null) replaced by the new one; null when the tally does not
    // hold the old contribution (a snapshot read across a concurrent change, or a damaged tally).
    private static ResolutionTally? TryReplace(ResolutionTally tally, ClaimContribution? old, ClaimContribution contribution)
    {
        try
        {
            return (old is null ? tally : tally.Remove(old)).Add(contribution);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // A rewritten total keeps the pass of its last recount, so applies during a rebuild pass do not make it recount again.
    private static TableEntity Marked(TableEntity updated, TableEntity? read)
    {
        if (read?.GetString(PassColumn) is { } pass)
        {
            updated[PassColumn] = pass;
        }

        return updated;
    }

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

    // The agent's row after the change, and the instrument's total when the agent's contribution to it changes; null
    // when the total read does not hold the agent's shown tally (a snapshot read across a concurrent change, or a
    // damaged total), so the caller reads again.
    private static List<TableTransactionAction>? TrySwap(
        string partition, QxId agentId, TableEntity? agent, TableEntity? total, (ResolutionTally Tally, bool Hidden) before, (ResolutionTally Tally, bool Hidden) after, long generation)
    {
        TableEntity row = new(partition, AgentRow(agentId)) { ["h"] = after.Hidden, ["g"] = generation };
        TallyColumns.Write(row, after.Tally);
        List<TableTransactionAction> actions = [Save(row, agent)];
        ResolutionTally shownBefore = before.Hidden ? ResolutionTally.Empty : before.Tally;
        ResolutionTally shownAfter = after.Hidden ? ResolutionTally.Empty : after.Tally;
        if (!shownBefore.Equals(shownAfter))
        {
            ResolutionTally moved;
            try
            {
                moved = TallyColumns.Read(total).Minus(shownBefore).Plus(shownAfter);
            }
            catch (ArgumentException)
            {
                return null;
            }

            TableEntity updated = Marked(new(partition, Total), total);
            TallyColumns.Write(updated, moved);
            actions.Add(Save(updated, total));
        }

        return actions;
    }

    // Both a lost race and a snapshot that does not add up end an attempt; after the last one the tallies are taken to
    // be damaged (a recount repairs them), which jobs classify as the item's own failure.
    private static void ThrowIfExhausted(int attempt, string partition)
    {
        if (attempt >= MaxAttempts)
        {
            throw new InvalidDataException($"The aggregate {partition} kept changing or disagrees with itself; the update is retried on redelivery, and the thesis aggregates rebuild recounts it.");
        }
    }
}
