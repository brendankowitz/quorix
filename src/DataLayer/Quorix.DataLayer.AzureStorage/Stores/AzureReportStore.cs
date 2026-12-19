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
/// after the anchor and on every replay, so a crash between the two is repaired only by an add retried with
/// the same report ID. A retried API request mints a new report ID, so it files a second report instead and
/// the first stays unlisted.
/// </summary>
/// <remarks>
/// TODO(Task 6): client idempotency keys will let a retried request reuse its report ID and so repair the
/// listing; until then an anchor without a list row is not repaired.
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

    public async Task<Page<ContentReport>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Reports.QueryPageAsync(StorageKeys.NodePartition(target), null, limit, continuationToken, cancellationToken);
        return new Page<ContentReport>([.. page.Items.Select(AccountEntities.ToReport)], page.ContinuationToken);
    }
}
