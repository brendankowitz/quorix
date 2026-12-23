// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IQuotaStore"/> with one counter row per subject, kind and window (<c>quota:{kind}:{start}</c>)
/// in the agent's <c>Agents</c> partition and the owner's <c>Owners</c> partition.
/// </summary>
/// <remarks>
/// Each counter moves by an ETag-conditional read-modify-write that retries on a lost race, so concurrent
/// callers never push a counter past its limit. The two counters are in different partitions, so the
/// agent unit is taken first and given back (by the same ETag loop) when the owner counter refuses.
/// The give-back ignores cancellation: once a unit is taken, returning it must finish before the call ends.
/// <para>
/// A charge with an ID also leaves a receipt, <c>charge:{kind}:{id}</c>, beside each counter it moved, in the same
/// batch, so a repeat sees what was already taken. The agent's receipt names the counter it moved (<c>w</c>)
/// and is marked settled (<c>d</c>) once the owner's unit is taken too. Only an unsettled receipt can be given back,
/// under its ETag, so when two attempts with one ID overlap, neither can return a unit the other was allowed on.
/// An error on the way leaves the receipts: the repeat takes only what is missing.
/// </para>
/// </remarks>
public sealed class AzureQuotaStore(StorageTables tables) : IQuotaStore
{
    private const int MaxAttempts = 64;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<QuotaDecision> TryConsumeAsync(
        QxId agentId,
        QxId ownerId,
        QuotaKind kind,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        int agentLimit,
        int? ownerLimit,
        Guid? chargeId,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(agentLimit);
        if (ownerLimit is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(limit, nameof(ownerLimit));
        }

        if (windowEnd <= windowStart)
        {
            throw new ArgumentException("The quota window must end after it starts.", nameof(windowEnd));
        }

        Counter agent = new(_tables.Agents, StorageKeys.ObjectPartition(agentId), StorageKeys.QuotaRow(kind, windowStart), windowEnd);
        Counter owner = new(_tables.Owners, StorageKeys.ObjectPartition(ownerId), StorageKeys.QuotaRow(kind, windowStart), windowEnd);

        if (chargeId is { } id)
        {
            return await ChargeOnceAsync(agent, agentLimit, owner, ownerLimit, StorageKeys.ChargeRow(kind, id), cancellationToken);
        }

        (bool agentTaken, int agentUsed) = await TryIncrementAsync(agent, agentLimit, cancellationToken);
        if (!agentTaken)
        {
            int? ownerSeen = ownerLimit is null ? null : await ReadAsync(owner, cancellationToken);
            return new QuotaDecision(false, QuotaSubject.Agent, agentUsed, ownerSeen, windowEnd);
        }

        if (ownerLimit is null)
        {
            return new QuotaDecision(true, null, agentUsed, null, windowEnd);
        }

        bool ownerTaken;
        int ownerUsed;
        try
        {
            (ownerTaken, ownerUsed) = await TryIncrementAsync(owner, ownerLimit.Value, cancellationToken);
        }
        catch (Exception ownerError)
        {
            // Cancelled, contended past the retry budget, a service error or a malformed counter: the agent
            // unit was taken for a request that will not proceed, so give it back before the error surfaces.
            try
            {
                await DecrementAsync(agent, CancellationToken.None);
            }
            catch (Exception giveBackError)
            {
                throw new AggregateException("The owner quota step failed and the agent unit could not be given back.", ownerError, giveBackError);
            }

            throw;
        }

        if (ownerTaken)
        {
            return new QuotaDecision(true, null, agentUsed, ownerUsed, windowEnd);
        }

        int agentAfter = await DecrementAsync(agent, CancellationToken.None);
        return new QuotaDecision(false, QuotaSubject.Owner, agentAfter, ownerUsed, windowEnd);
    }

    public async Task PurgeChargesAsync(QxId agentId, QxId? ownerId, DateTimeOffset endedBefore, CancellationToken cancellationToken)
    {
        await PurgeReceiptsAsync(_tables.Agents, agentId, endedBefore, cancellationToken);
        if (ownerId is { } owner)
        {
            await PurgeReceiptsAsync(_tables.Owners, owner, endedBefore, cancellationToken);
        }
    }

    public Task<int> GetUsedAsync(QuotaSubject subject, QxId id, QuotaKind kind, DateTimeOffset windowStart, CancellationToken cancellationToken)
    {
        TableClient table = subject switch
        {
            QuotaSubject.Agent => _tables.Agents,
            QuotaSubject.Owner => _tables.Owners,
            _ => throw new ArgumentOutOfRangeException(nameof(subject), subject, "Unknown quota subject."),
        };

        // The window end is not part of the key; ReadAsync never writes, so any end will do.
        return ReadAsync(new Counter(table, StorageKeys.ObjectPartition(id), StorageKeys.QuotaRow(kind, windowStart), windowStart), cancellationToken);
    }

    private static async Task PurgeReceiptsAsync(TableClient table, QxId subject, DateTimeOffset endedBefore, CancellationToken cancellationToken)
    {
        string filter = $"{TableOperations.PrefixFilter(StorageKeys.ObjectPartition(subject), StorageKeys.ChargePrefix)} and {TableClient.CreateQueryFilter($"x le {Values.Ticks(endedBefore)}")}";
        int purged = 0;
        await foreach (TableEntity receipt in table.QueryAsync<TableEntity>(filter, maxPerPage: IQuotaStore.PurgeBatch, cancellationToken: cancellationToken))
        {
            await table.DeleteIfUnchangedAsync(receipt, cancellationToken);
            if (++purged >= IQuotaStore.PurgeBatch)
            {
                break;
            }
        }
    }

    private static async Task<QuotaDecision> ChargeOnceAsync(Counter agent, int agentLimit, Counter owner, int? ownerLimit, string receiptRow, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            (Take agentTake, int agentUsed) = await TakeOnceAsync(agent, agentLimit, receiptRow, settled: ownerLimit is null, cancellationToken);
            if (agentTake != Take.Held)
            {
                int? ownerSeen = ownerLimit is null ? null : await ReadAsync(owner, cancellationToken);
                return new QuotaDecision(agentTake == Take.Settled, agentTake == Take.Settled ? null : QuotaSubject.Agent, agentUsed, ownerSeen, agent.WindowEnd);
            }

            int? ownerUsed = null;
            if (ownerLimit is { } limit)
            {
                (Take ownerTake, ownerUsed) = await TakeOnceAsync(owner, limit, receiptRow, settled: true, cancellationToken);
                if (ownerTake == Take.Refused)
                {
                    bool settledMeanwhile = !await GiveBackAsync(agent, receiptRow);
                    return new QuotaDecision(settledMeanwhile, settledMeanwhile ? null : QuotaSubject.Owner, await ReadAsync(agent, CancellationToken.None), ownerUsed, agent.WindowEnd);
                }
            }

            if (await TrySettleAsync(agent, receiptRow, cancellationToken))
            {
                return new QuotaDecision(true, null, agentUsed, ownerUsed, agent.WindowEnd);
            }

            // Another attempt with this ID was refused by the owner in its window and gave the agent unit back: take it again.
            // If another charge has filled that place, this one is refused, and the owner's unit stays with the ID for the
            // next attempt: given back here, it could be missing from an attempt that has just been allowed on it.
            await BackOffAsync(attempt, cancellationToken);
        }

        throw TooContended(agent);
    }

    /// <summary>
    /// Takes one unit and writes its receipt in one batch, unless the receipt is already there. The counter is read before
    /// the receipt: a counter this very ID filled is then always seen with its receipt, never as a refusal.
    /// </summary>
    private static async Task<(Take Take, int Used)> TakeOnceAsync(Counter counter, int limit, string receiptRow, bool settled, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? row = await counter.Table.GetAsync(counter.PartitionKey, counter.RowKey, cancellationToken);
            int used = row is null ? 0 : Values.Int(row, "n");
            if (await counter.Table.GetAsync(counter.PartitionKey, receiptRow, cancellationToken) is { } receipt)
            {
                return (Values.Bool(receipt, "d") ? Take.Settled : Take.Held, used);
            }

            if (used >= limit)
            {
                return (Take.Refused, used);
            }

            TableEntity next = counter.Row(used + 1);
            TableEntity taken = new(counter.PartitionKey, receiptRow) { ["w"] = counter.RowKey, ["x"] = Values.Ticks(counter.WindowEnd), ["d"] = settled };
            if (await counter.Table.TrySubmitAsync(
                [
                    row is null ? new TableTransactionAction(TableTransactionActionType.Add, next) : new TableTransactionAction(TableTransactionActionType.UpdateReplace, next, row.ETag),
                    new TableTransactionAction(TableTransactionActionType.Add, taken),
                ],
                cancellationToken))
            {
                return (settled ? Take.Settled : Take.Held, used + 1);
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        throw TooContended(counter);
    }

    /// <summary>Marks the agent's receipt settled, whoever took the unit; false when it was given back meanwhile.</summary>
    private static async Task<bool> TrySettleAsync(Counter counter, string receiptRow, CancellationToken cancellationToken)
    {
        // Merged, not replaced: the receipt may name the counter of an earlier window.
        TableEntity settled = new(counter.PartitionKey, receiptRow) { ["d"] = true };
        return await counter.Table.TrySubmitAsync([new TableTransactionAction(TableTransactionActionType.UpdateMerge, settled, ETag.All)], cancellationToken);
    }

    /// <summary>
    /// Returns the unit of an unsettled receipt to the counter it came from and deletes the receipt, in one batch. True
    /// when the ID holds no unit afterwards; false when another attempt settled it, so the unit stays. Not cancellable, as above.
    /// </summary>
    private static async Task<bool> GiveBackAsync(Counter counter, string receiptRow)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? receipt = await counter.Table.GetAsync(counter.PartitionKey, receiptRow, CancellationToken.None);
            if (receipt is null)
            {
                return true;
            }

            if (Values.Bool(receipt, "d"))
            {
                return false;
            }

            string counterRow = Values.String(receipt, "w");
            TableEntity row = await counter.Table.GetAsync(counter.PartitionKey, counterRow, CancellationToken.None)
                ?? throw new InvalidOperationException($"Quota counter {counter.PartitionKey}/{counterRow} disappeared before its unit was returned.");
            TableEntity next = new(counter.PartitionKey, counterRow) { ["n"] = Math.Max(0, Values.Int(row, "n") - 1), ["x"] = Values.Long(row, "x") };
            if (await counter.Table.TrySubmitAsync(
                [
                    new TableTransactionAction(TableTransactionActionType.UpdateReplace, next, row.ETag),
                    new TableTransactionAction(TableTransactionActionType.Delete, receipt, receipt.ETag),
                ],
                CancellationToken.None))
            {
                return true;
            }

            await BackOffAsync(attempt, CancellationToken.None);
        }

        throw new InvalidOperationException($"Could not return a unit to quota counter {counter.PartitionKey}/{counter.RowKey}; its charge holds it until the request is retried.");
    }

    private static InvalidOperationException TooContended(Counter counter) =>
        new($"Quota counter {counter.PartitionKey}/{counter.RowKey} is too contended; retry the request.");

    private static async Task<int> ReadAsync(Counter counter, CancellationToken cancellationToken) =>
        await counter.Table.GetAsync(counter.PartitionKey, counter.RowKey, cancellationToken) is { } row ? Values.Int(row, "n") : 0;

    private static async Task<(bool Taken, int Used)> TryIncrementAsync(Counter counter, int limit, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? row = await counter.Table.GetAsync(counter.PartitionKey, counter.RowKey, cancellationToken);
            int used = row is null ? 0 : Values.Int(row, "n");
            if (used >= limit)
            {
                return (false, used);
            }

            TableEntity next = counter.Row(used + 1);
            bool written = row is null
                ? await counter.Table.TryAddAsync(next, cancellationToken) is not null
                : (await counter.Table.TryReplaceAsync(next, row.Token(), cancellationToken)).Status == ConditionalWriteStatus.Updated;
            if (written)
            {
                return (true, used + 1);
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        throw TooContended(counter);
    }

    private static async Task<int> DecrementAsync(Counter counter, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity row = await counter.Table.GetAsync(counter.PartitionKey, counter.RowKey, cancellationToken)
                ?? throw new InvalidOperationException($"Quota counter {counter.PartitionKey}/{counter.RowKey} disappeared before its unit was returned.");
            int used = Math.Max(0, Values.Int(row, "n") - 1);
            if ((await counter.Table.TryReplaceAsync(counter.Row(used), row.Token(), cancellationToken)).Status == ConditionalWriteStatus.Updated)
            {
                return used;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        throw new InvalidOperationException($"Could not return a unit to quota counter {counter.PartitionKey}/{counter.RowKey}; it reads one high until the window ends.");
    }

    /// <summary>A short, jittered pause after the first few lost races, so contenders spread out.</summary>
    private static Task BackOffAsync(int attempt, CancellationToken cancellationToken) =>
        attempt < 3 ? Task.CompletedTask : Task.Delay(Random.Shared.Next(1, Math.Min(50, attempt * 5)), cancellationToken);

    /// <summary>What a charge's ID holds of one counter.</summary>
    private enum Take
    {
        /// <summary>Nothing: the counter is full.</summary>
        Refused,

        /// <summary>One unit, which is given back if the owner refuses.</summary>
        Held,

        /// <summary>One unit for good.</summary>
        Settled,
    }

    private sealed record Counter(TableClient Table, string PartitionKey, string RowKey, DateTimeOffset WindowEnd)
    {
        public TableEntity Row(int used) => new(PartitionKey, RowKey) { ["n"] = used, ["x"] = Values.Ticks(WindowEnd) };
    }
}
