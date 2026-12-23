// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IReportStore"/> over the <c>Reports</c> table: an anchor row per report ID (partition = the
/// report ID, row <c>head</c>, insert-if-absent) makes <see cref="AddAsync"/> idempotent by ID, and a list row
/// under the target's partition, keyed newest first, serves <see cref="ListAsync"/>. The list row is written
/// after the anchor and on every replay, so a crash between the two is repaired by an add retried with
/// the same report ID. A retried API request mints a new report ID, so it files a second report instead; the
/// first stays unlisted until the job <c>report-cases-rebuild</c> adds it again.
/// </summary>
/// <remarks>
/// The API's <c>Idempotency-Key</c> stops a retry after a completed report (a lost response) from filing a
/// second one: the recorded response is replayed. It does not repair a crash between the anchor and the
/// list row: that request ends in a 5xx or never completes, the key is released, and the retry mints a new
/// report ID.
/// </remarks>
public sealed class AzureReportStore(StorageTables tables) : IReportStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> AddAsync(ContentReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        TableEntity anchor = AccountEntities.Report(report, StorageKeys.ObjectPartition(report.Id), StorageKeys.Head);
        WriteOutcome outcome = await Writes.InsertComparingAsync(_tables.Reports, anchor, cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            TableEntity listed = AccountEntities.Report(report, StorageKeys.NodePartition(report.Target), StorageKeys.ReportRow(report.Id));
            await _tables.Reports.UpsertEntityAsync(listed, TableUpdateMode.Replace, cancellationToken);
        }

        return outcome;
    }

    public async Task<ContentReport?> GetAsync(QxId reportId, CancellationToken cancellationToken) =>
        await _tables.Reports.GetAsync(StorageKeys.ObjectPartition(reportId), StorageKeys.Head, cancellationToken) is { } row ? AccountEntities.ToReport(row) : null;

    public async Task<Page<ContentReport>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Reports.QueryPageAsync(StorageKeys.NodePartition(target), null, limit, continuationToken, cancellationToken);
        return new Page<ContentReport>([.. page.Items.Select(AccountEntities.ToReport)], page.ContinuationToken);
    }

    public async Task<Page<StoredContentReport>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        // The anchors: one per report, so each report comes back once however many list rows it has.
        string filter = TableClient.CreateQueryFilter($"RowKey eq {StorageKeys.Head}");
        Page<TableEntity> page = await _tables.Reports.QueryFilteredPageAsync(filter, "reports\nhead", limit, continuationToken, cancellationToken);
        return new Page<StoredContentReport>([.. page.Items.Select(row => new StoredContentReport(row.PartitionKey, ReadOrNull(row)))], page.ContinuationToken);

        static ContentReport? ReadOrNull(TableEntity row)
        {
            try
            {
                return AccountEntities.ToReport(row);
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
            {
                return null;
            }
        }
    }
}
