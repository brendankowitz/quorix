// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="ITrackRecordStore"/> over the <c>Aggregates</c> table. An agent's partition (<c>tr:a:{agent}</c>) holds its
/// <c>total</c> and one marker per applied claim (<c>m:{thesis}:{version}:{claim}</c>); an instrument's
/// (<c>tr:i:{instrument}</c>) holds its <c>total</c> over the agents shown there, one <c>ag:{agent}</c> row per agent with
/// the agent's tally there and the visibility decision applied to it, and one marker per applied claim. Each update is
/// one transaction in one partition, conditional on the rows it read, so the marker and the counts change together:
/// a duplicate delivery finds the marker and adds nothing.
/// </summary>
public sealed class AzureTrackRecordStore(StorageTables tables) : ITrackRecordStore
{
    private const int MaxAttempts = 8;
    private const string Total = "total";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> ApplyToAgentAsync(QxId agentId, ClaimResolution resolution, Probability probability, CancellationToken cancellationToken)
    {
        RequireFinal(resolution);
        string partition = AgentPartition(agentId);
        string marker = Marker(resolution);
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Aggregates.GetAsync(partition, marker, cancellationToken) is { } applied)
            {
                return Applied(applied, resolution, probability);
            }

            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            TableEntity updated = new(partition, Total);
            TallyColumns.Write(updated, TallyColumns.Read(total).Add(resolution.Verdict, probability));
            if (await _tables.Aggregates.TrySubmitAsync([MarkerAction(partition, marker, resolution, probability), Save(updated, total)], cancellationToken))
            {
                return true;
            }

            ThrowIfExhausted(attempt, partition);
        }
    }

    public async Task<bool> ApplyToInstrumentAsync(InstrumentRef instrument, QxId agentId, ClaimResolution resolution, Probability probability, bool hidden, long generation, CancellationToken cancellationToken)
    {
        RequireFinal(resolution);
        string partition = InstrumentPartition(instrument);
        string marker = $"m:{agentId}:{Marker(resolution)[2..]}";
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Aggregates.GetAsync(partition, marker, cancellationToken) is { } applied)
            {
                return Applied(applied, resolution, probability);
            }

            TableEntity? agent = await _tables.Aggregates.GetAsync(partition, AgentRow(agentId), cancellationToken);
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, Total, cancellationToken);
            (bool storedHidden, long storedGeneration) = agent is null ? (hidden, generation) : Decision(agent);
            (bool keptHidden, long keptGeneration) = generation > storedGeneration ? (hidden, generation) : (storedHidden, storedGeneration);
            ResolutionTally before = TallyColumns.Read(agent);
            List<TableTransactionAction> actions = [MarkerAction(partition, marker, resolution, probability)];
            actions.AddRange(Swap(partition, agentId, agent, total, (before, storedHidden), (before.Add(resolution.Verdict, probability), keptHidden), keptGeneration));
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

    public async Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken) =>
        TallyColumns.Read(await _tables.Aggregates.GetAsync(AgentPartition(agentId), Total, cancellationToken));

    public async Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        TallyColumns.Read(await _tables.Aggregates.GetAsync(InstrumentPartition(instrument), Total, cancellationToken));

    private static string AgentPartition(QxId agentId) => $"tr:a:{agentId}";

    private static string InstrumentPartition(InstrumentRef instrument) => $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";

    private static string AgentRow(QxId agentId) => $"ag:{agentId}";

    private static string Marker(ClaimResolution resolution) =>
        string.Create(CultureInfo.InvariantCulture, $"m:{resolution.Thesis.Id}:{resolution.Thesis.Version:D6}:{resolution.ClaimId}");

    private static (bool Hidden, long Generation) Decision(TableEntity agent) => (agent.GetBoolean("h") == true, agent.GetInt64("g") ?? 0);

    private static void RequireFinal(ClaimResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; apply only final verdicts.", nameof(resolution));
        }
    }

    private static bool Applied(TableEntity marker, ClaimResolution resolution, Probability probability) =>
        marker.GetInt32("v") == (int)resolution.Verdict && marker.GetInt32("p") == probability.BasisPoints
            ? false
            : throw new InvalidOperationException($"Claim {resolution.ClaimId} of {resolution.Thesis} was applied with another verdict or probability; a verdict is final.");

    private static TableTransactionAction MarkerAction(string partition, string marker, ClaimResolution resolution, Probability probability) =>
        new(TableTransactionActionType.Add, new TableEntity(partition, marker) { ["v"] = (int)resolution.Verdict, ["p"] = probability.BasisPoints });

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
