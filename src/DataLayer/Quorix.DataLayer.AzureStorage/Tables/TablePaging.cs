// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>
/// The one way a store reads "the first row" of an ordered range, or whether one exists. The service may return a page
/// with no entities (or fewer than asked) and a continuation token, so reading one page is never enough: these follow
/// the continuation, empty pages included, until a row qualifies or the range is exhausted.
/// </summary>
internal static class TablePaging
{
    /// <summary>
    /// The most service pages one read of an anonymous search follows. A range inside one partition is one page; more
    /// come only when the service cuts a read short.
    /// </summary>
    public const int SearchPages = 3;

    private const int PageSize = 10;

    /// <summary>The first entity, in key order, of one partition whose row key starts with <paramref name="prefix"/>; null when there is none.</summary>
    public static Task<TableEntity?> FirstAsync(this TableClient table, string partitionKey, string prefix, CancellationToken cancellationToken) =>
        table.FirstMatchingAsync(partitionKey, prefix, static _ => true, cancellationToken);

    /// <summary>
    /// The first entity, in key order, of one partition whose row key starts with <paramref name="prefix"/> and that
    /// <paramref name="matches"/>; null when there is none. Every row before it is read, so callers keep the rows a
    /// predicate can skip few by design.
    /// </summary>
    public static async Task<TableEntity?> FirstMatchingAsync(
        this TableClient table, string partitionKey, string prefix, Func<TableEntity, bool> matches, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(matches);
        await foreach (TableEntity entity in table.QueryAsync<TableEntity>(TableOperations.PrefixFilter(partitionKey, prefix), maxPerPage: PageSize, cancellationToken: cancellationToken))
        {
            if (matches(entity))
            {
                return entity;
            }
        }

        return null;
    }

    /// <summary>
    /// <see cref="FirstMatchingAsync(TableClient, string, string, Func{TableEntity, bool}, CancellationToken)"/> with a
    /// predicate that reads storage itself (a point read per row it cannot decide from the row alone).
    /// </summary>
    public static async Task<TableEntity?> FirstMatchingAsync(
        this TableClient table, string partitionKey, string prefix, Func<TableEntity, CancellationToken, ValueTask<bool>> matches, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(matches);
        await foreach (TableEntity entity in table.QueryAsync<TableEntity>(TableOperations.PrefixFilter(partitionKey, prefix), maxPerPage: PageSize, cancellationToken: cancellationToken))
        {
            if (await matches(entity, cancellationToken))
            {
                return entity;
            }
        }

        return null;
    }

    /// <summary>
    /// The entities, in key order, of one partition whose row key starts with <paramref name="prefix"/>, up to and
    /// excluding the first that <paramref name="stop"/> accepts: the head of an ordered range read until a boundary.
    /// </summary>
    public static async Task<List<TableEntity>> TakeUntilAsync(
        this TableClient table, string partitionKey, string prefix, Func<TableEntity, bool> stop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stop);
        List<TableEntity> taken = [];
        await foreach (TableEntity entity in table.QueryAsync<TableEntity>(TableOperations.PrefixFilter(partitionKey, prefix), maxPerPage: PageSize * 5, cancellationToken: cancellationToken))
        {
            if (stop(entity))
            {
                break;
            }

            taken.Add(entity);
        }

        return taken;
    }

    /// <summary>
    /// Up to <paramref name="max"/> entities, in key order, of one partition with <paramref name="from"/> &lt;= row key
    /// &lt; <paramref name="before"/>, read through every page (empty ones included) until enough are read or the range ends.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="partitionKey">The partition.</param>
    /// <param name="from">The first row key of the range.</param>
    /// <param name="before">The first row key after the range.</param>
    /// <param name="max">The most entities to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="maxPages">
    /// The most service pages to read, for a caller whose work must be bounded. Fewer entities than asked mean that the
    /// range ended, so a range that needs more pages is thrown as a storage fault and never returned as a part.
    /// </param>
    /// <exception cref="TimeoutException">The range needs more than <paramref name="maxPages"/> pages.</exception>
    public static async Task<List<TableEntity>> TakeRangeAsync(
        this TableClient table, string partitionKey, string from, string before, int max, CancellationToken cancellationToken, int maxPages = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        List<TableEntity> taken = [];
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey} and RowKey ge {from} and RowKey lt {before}");
        int pages = 0;
        await foreach (Azure.Page<TableEntity> page in table.QueryAsync<TableEntity>(filter, maxPerPage: Math.Min(max, 1_000), cancellationToken: cancellationToken).AsPages())
        {
            taken.AddRange(page.Values.Take(max - taken.Count));
            if (taken.Count == max)
            {
                break;
            }

            if (++pages == maxPages && !string.IsNullOrEmpty(page.ContinuationToken))
            {
                throw new TimeoutException($"A range of table {table.Name} is not read after {maxPages} pages; storage is answering in parts.");
            }
        }

        return taken;
    }
}
