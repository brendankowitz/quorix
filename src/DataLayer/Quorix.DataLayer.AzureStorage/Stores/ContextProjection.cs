// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Contexts;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// Maintains the <c>ByContext</c> projection: one pointer row per tag of the object's context, whose row
/// key embeds the ordering score. The home row (<c>ctx:{hash}</c>) carries <c>pk</c>, the pointer row keys
/// that may still exist, so every save removes all stale keys, including those a crashed save left behind.
/// </summary>
/// <remarks>
/// A save is: (1) write the home row with <c>pk</c> = previous <c>pk</c> ∪ previous key ∪ new key
/// (ETag-conditional; this is the commit point); (2) upsert the new pointer rows and delete every other key
/// in <c>pk</c> from every tag partition; (3) trim <c>pk</c> to the new key with the ETag from step 1 (or,
/// with nothing to trim, re-read the home row). A crash after step 1 leaves the extra keys listed, so the
/// next save deletes them.
/// <para>
/// When step 3 finds the home row moved, another save committed while step 2 ran: step 2 may have left an
/// orphan pointer, or deleted the other save's live pointer when its key was one of ours. The save then
/// repairs: it re-reads the home row, upserts the pointer for the current key and deletes every other key
/// it touched, repeating (bounded) while the row keeps moving.
/// </para>
/// <para>
/// Readers check each pointer against the home row, skip stale ones and delete them (ETag-conditional), so
/// a page can hold fewer items than asked (the Page contract allows it).
/// </para>
/// </remarks>
internal static class ContextProjection
{
    /// <summary>The home-row property listing the pointer row keys that may exist.</summary>
    public const string PendingKeys = "pk";

    private const int MaxRepairAttempts = 4;

    /// <summary>The <c>ByContext</c> partitions of a context: one per tag in each dimension.</summary>
    public static IEnumerable<string> Partitions(Context context) =>
        Enum.GetValues<ContextDimension>().SelectMany(d => context[d].Select(tag => StorageKeys.ContextTagPartition(d, tag)));

    /// <summary>
    /// Saves <paramref name="home"/> with the Domain's conditional rules (insert when
    /// <paramref name="expected"/> is null) and moves the projection. Returns the token of the home row
    /// as the caller will next see it.
    /// </summary>
    public static async Task<ConditionalWriteResult> SaveAsync(
        TableClient homeTable,
        TableClient byContext,
        TableEntity home,
        VersionToken? expected,
        Context context,
        string newKey,
        Func<TableEntity, string> keyOf,
        Func<string, string, TableEntity> pointer,
        CancellationToken cancellationToken)
    {
        TableEntity? previous = expected is null ? null : await homeTable.GetAsync(home.PartitionKey, home.RowKey, cancellationToken);
        if (expected is not null && previous is null)
        {
            return ConditionalWriteResult.NotFound;
        }

        if (previous is not null && previous.Token() != expected)
        {
            return ConditionalWriteResult.PreconditionFailed;
        }

        SortedSet<string> pending = new(StringComparer.Ordinal) { newKey };
        if (previous is not null)
        {
            pending.Add(keyOf(previous));
            pending.UnionWith(Keys(previous));
        }

        home[PendingKeys] = string.Join(',', pending);
        ConditionalWriteResult saved = await homeTable.SaveAsync(home, expected, cancellationToken);
        if (saved.Status != ConditionalWriteStatus.Updated)
        {
            return saved;
        }

        string[] stale = [.. pending.Where(k => k != newKey)];
        await ProjectAsync(byContext, context, newKey, stale, pointer, cancellationToken);

        VersionToken savedToken = saved.Version ?? throw new InvalidOperationException("An updated write carries its token.");
        if (stale.Length > 0)
        {
            home[PendingKeys] = newKey;
            ConditionalWriteResult trimmed = await homeTable.TryReplaceAsync(home, savedToken, cancellationToken);
            if (trimmed.Status == ConditionalWriteStatus.Updated)
            {
                return trimmed;
            }
        }
        else if ((await homeTable.GetAsync(home.PartitionKey, home.RowKey, cancellationToken))?.Token() == savedToken)
        {
            return saved;
        }

        // Another save committed while our projection step ran, so our upsert may have left an orphan
        // pointer, or our deletes may have removed the other save's live pointer (when its key was one of
        // ours). Converge on whatever the home row says now.
        await RepairAsync(homeTable, byContext, home.PartitionKey, home.RowKey, context, [.. pending], keyOf, pointer, cancellationToken);
        return saved;
    }

    private static async Task ProjectAsync(
        TableClient byContext,
        Context context,
        string liveKey,
        IReadOnlyCollection<string> staleKeys,
        Func<string, string, TableEntity> pointer,
        CancellationToken cancellationToken)
    {
        List<Task> writes = [];
        foreach (string partition in Partitions(context))
        {
            writes.Add(byContext.UpsertEntityAsync(pointer(partition, liveKey), TableUpdateMode.Replace, cancellationToken));
            writes.AddRange(staleKeys.Select(k => byContext.DeleteIfExistsAsync(partition, k, cancellationToken)));
        }

        await Task.WhenAll(writes);
    }

    /// <summary>
    /// Writes the pointer for the home row's current key and deletes every other key this save touched,
    /// then checks the home row did not move meanwhile; repeats (bounded) while it keeps moving. Whatever
    /// a still-running save leaves is removed by that save's own repair or by readers.
    /// </summary>
    private static async Task RepairAsync(
        TableClient homeTable,
        TableClient byContext,
        string partitionKey,
        string rowKey,
        Context context,
        HashSet<string> touched,
        Func<TableEntity, string> keyOf,
        Func<string, string, TableEntity> pointer,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxRepairAttempts; attempt++)
        {
            TableEntity? current = await homeTable.GetAsync(partitionKey, rowKey, cancellationToken);
            if (current is null)
            {
                await ProjectDeletesAsync(byContext, context, touched, cancellationToken);
                return;
            }

            string currentKey = keyOf(current);
            touched.Add(currentKey);
            await ProjectAsync(byContext, context, currentKey, [.. touched.Where(k => k != currentKey)], pointer, cancellationToken);
            if ((await homeTable.GetAsync(partitionKey, rowKey, cancellationToken))?.ETag == current.ETag)
            {
                return;
            }
        }
    }

    private static Task ProjectDeletesAsync(TableClient byContext, Context context, IEnumerable<string> keys, CancellationToken cancellationToken) =>
        Task.WhenAll(Partitions(context).SelectMany(partition => keys.Select(k => byContext.DeleteIfExistsAsync(partition, k, cancellationToken))));

    private static string[] Keys(TableEntity home) =>
        home.GetString(PendingKeys) is { Length: > 0 } keys ? keys.Split(',') : [];

    /// <summary>Reads a page of pointer rows and resolves each to its current value, dropping (and deleting) stale rows.</summary>
    public static async Task<Page<T>> ReadAsync<T>(
        TableClient byContext,
        string partition,
        string prefix,
        int limit,
        string? continuationToken,
        Func<TableEntity, CancellationToken, Task<T?>> resolve,
        Func<T, string> currentRowKey,
        CancellationToken cancellationToken)
        where T : class
    {
        Page<TableEntity> page = await byContext.QueryPageAsync(partition, prefix, limit, continuationToken, cancellationToken);
        T?[] values = await Task.WhenAll(page.Items.Select(async row =>
        {
            T? value = await resolve(row, cancellationToken);
            if (value is not null && currentRowKey(value) == row.RowKey)
            {
                return value;
            }

            // Stale (left by a crashed or overlapped save): prune it, unless it was rewritten since read.
            await byContext.DeleteIfUnchangedAsync(row, cancellationToken);
            return null;
        }));
        return new Page<T>([.. values.OfType<T>()], page.ContinuationToken);
    }
}
