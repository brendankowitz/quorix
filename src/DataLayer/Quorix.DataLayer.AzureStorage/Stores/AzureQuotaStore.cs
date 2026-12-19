// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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

        throw new InvalidOperationException($"Quota counter {counter.PartitionKey}/{counter.RowKey} is too contended; retry the request.");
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

    private sealed record Counter(TableClient Table, string PartitionKey, string RowKey, DateTimeOffset WindowEnd)
    {
        public TableEntity Row(int used) => new(PartitionKey, RowKey) { ["n"] = used, ["x"] = Values.Ticks(WindowEnd) };
    }
}
