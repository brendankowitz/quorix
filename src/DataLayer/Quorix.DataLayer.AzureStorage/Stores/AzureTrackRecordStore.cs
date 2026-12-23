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
    private const int MaxBackOffMilliseconds = 100;
    private const int MaxPageSize = 1_000;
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
            if (TryReplace(TallyColumns.Read(total), old, contribution) is { } replaced)
            {
                TableEntity updated = new(partition, Total);
                TallyColumns.Write(updated, replaced);
                if (await _tables.Aggregates.TrySubmitAsync([ContributionAction(partition, row, stored, contribution), Save(updated, total)], cancellationToken))
                {
                    return true;
                }
            }

            await RetryAfterAsync(attempt, partition, cancellationToken);
        }
    }

    public async Task<bool> ApplyToInstrumentAsync(
        InstrumentRef instrument, QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, bool hidden, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        string partition = InstrumentPartition(instrument);
        string row = InstrumentContributionRow(agentId, thesis, claimId);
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

            await RetryAfterAsync(attempt, partition, cancellationToken);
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

            await RetryAfterAsync(attempt, partition, cancellationToken);
        }
    }

    public async Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken) =>
        TallyColumns.Read(await _tables.Aggregates.GetAsync(AgentPartition(agentId), Total, cancellationToken));

    public async Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        TallyColumns.Read(await _tables.Aggregates.GetAsync(InstrumentPartition(instrument), Total, cancellationToken));

    public async Task<InstrumentContributionPage> ListInstrumentContributionsAsync(
        InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxPageSize);
        Page<TableEntity> page = await _tables.Aggregates.QueryPageAsync(InstrumentPartition(instrument), ContributionPrefix, limit, continuationToken, cancellationToken);
        List<InstrumentContribution> items = new(page.Items.Count);
        List<string> damaged = [];
        foreach (TableEntity row in page.Items)
        {
            try
            {
                items.Add(ReadInstrumentContribution(row));
            }
            catch (InvalidDataException)
            {
                damaged.Add(row.RowKey);
            }
        }

        return new InstrumentContributionPage(items, damaged, page.ContinuationToken);
    }

    private static string AgentPartition(QxId agentId) => $"tr:a:{agentId}";

    private static string InstrumentPartition(InstrumentRef instrument) => $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";

    private static string AgentRow(QxId agentId) => $"ag:{agentId}";

    private static string ContributionRow(VersionRef thesis, QxId claimId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ContributionPrefix}{thesis.Id}:{thesis.Version:D6}:{claimId}");

    private static string InstrumentContributionRow(QxId agentId, VersionRef thesis, QxId claimId) =>
        $"{ContributionPrefix}{agentId}:{ContributionRow(thesis, claimId)[ContributionPrefix.Length..]}";

    // An instrument's contribution row, m:{agent}:{thesis}:{version}:{claim}. A key that is not spelled as this store
    // writes it is damaged: it would name the same claim as the real row.
    private static InstrumentContribution ReadInstrumentContribution(TableEntity row)
    {
        string[] parts = row.RowKey.Split(':');
        if (parts.Length != 5
            || !QxId.TryParse(parts[1], out QxId agent)
            || !QxId.TryParse(parts[2], out QxId thesis)
            || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            || version < 1
            || !QxId.TryParse(parts[4], out QxId claim)
            || row.RowKey != InstrumentContributionRow(agent, new VersionRef(thesis, version), claim))
        {
            throw new InvalidDataException($"Row key {row.RowKey} is not an instrument's contribution row.");
        }

        return new InstrumentContribution(agent, new VersionRef(thesis, version), claim, TallyColumns.ReadContribution(row));
    }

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

            TableEntity updated = new(partition, Total);
            TallyColumns.Write(updated, moved);
            actions.Add(Save(updated, total));
        }

        return actions;
    }

    // Both a lost race and a snapshot that does not add up end an attempt; after the last one the tallies are taken to
    // be damaged (the aggregates rebuild clears and recomputes them), which jobs classify as the item's own failure.
    // Between attempts a jittered pause, growing with each loss, spreads the writers of one partition apart: retried at
    // once, an apply (three reads, then a transaction) keeps losing to a quicker writer of the same rows, such as a run
    // of ban decisions, and could spend every attempt on a partition that is only busy, not damaged.
    private static Task RetryAfterAsync(int attempt, string partition, CancellationToken cancellationToken)
    {
        if (attempt >= MaxAttempts)
        {
            throw new InvalidDataException($"The aggregate {partition} kept changing or disagrees with itself; the update is retried on redelivery, and the aggregates rebuild recomputes it.");
        }

        return Task.Delay(Random.Shared.Next(1, Math.Min(MaxBackOffMilliseconds, 5 << attempt)), cancellationToken);
    }
}
