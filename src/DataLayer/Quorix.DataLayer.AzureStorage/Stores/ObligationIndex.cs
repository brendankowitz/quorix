// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// The <c>ByAgent</c> obligation index (<see cref="StorageKeys.ObligationRow"/>): one row per unreviewed version, keyed by
/// the earliest trigger on its <see cref="StorageKeys.ThesisVersionRow"/>, written and moved in one transaction with that
/// row by <see cref="AzureThesisStore"/> and removed with it when the retrospective is published.
/// </summary>
internal static class ObligationIndex
{
    /// <summary>The earliest trigger time on an obligation row, or null when it has none.</summary>
    public static long? Earliest(TableEntity row) =>
        new[] { row.GetInt64("x"), row.GetInt64("k"), row.GetInt64("e") }.Where(t => t is not null).Min();

    /// <summary>The index row of a version whose earliest trigger is <paramref name="earliest"/>.</summary>
    public static TableEntity Row(string agentPartition, long earliest, VersionRef thesis) =>
        new(agentPartition, StorageKeys.ObligationRow(earliest, thesis)) { ["th"] = Values.Version(thesis) };

    /// <summary>
    /// Removes an obligation row and its index row in one transaction; when either is already gone (a crash part way, or
    /// a concurrent removal), each is deleted on its own, by key. Never scans the index: an index row a crash left under
    /// another key (one written before the index existed) is removed by the listing that meets it
    /// (<see cref="AzureThesisStore"/> deletes the index row it was listed through once the version is reviewed).
    /// </summary>
    public static async Task RemoveAsync(TableClient byAgent, TableEntity row, CancellationToken cancellationToken)
    {
        VersionRef thesis = Values.Version(row, "th");
        string? indexKey = Earliest(row) is { } earliest ? StorageKeys.ObligationRow(earliest, thesis) : null;
        List<TableTransactionAction> actions = [new(TableTransactionActionType.Delete, row, Azure.ETag.All)];
        if (indexKey is not null)
        {
            actions.Add(new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(row.PartitionKey, indexKey), Azure.ETag.All));
        }

        if (!await byAgent.TrySubmitAsync(actions, cancellationToken))
        {
            await byAgent.DeleteIfExistsAsync(row.PartitionKey, row.RowKey, cancellationToken);
            if (indexKey is not null)
            {
                await byAgent.DeleteIfExistsAsync(row.PartitionKey, indexKey, cancellationToken);
            }
        }
    }
}
