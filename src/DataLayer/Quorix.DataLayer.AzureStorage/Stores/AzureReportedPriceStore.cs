// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IReportedPriceStore"/> over the <c>ReportedPrices</c> table. The report rows are keyed newest first, so a
/// listing is one short range; the agent's own row names its report, and both change in one transaction conditional on it.
/// </summary>
public sealed class AzureReportedPriceStore(StorageTables tables) : IReportedPriceStore
{
    private const int MaxAttempts = 12;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> TryPutAsync(ReportedPrice report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        TableEntity row = ReportedPriceEntities.Report(report);
        TableEntity reporter = ReportedPriceEntities.Reporter(report);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            List<TableTransactionAction> actions = [new(TableTransactionActionType.UpsertReplace, row)];
            if (await _tables.ReportedPrices.GetAsync(reporter.PartitionKey, reporter.RowKey, cancellationToken) is not { } stored)
            {
                actions.Add(new(TableTransactionActionType.Add, reporter));
            }
            else
            {
                actions.Add(new(TableTransactionActionType.UpdateReplace, reporter, stored.ETag));
                foreach (TableEntity last in await LastAsync(stored, cancellationToken))
                {
                    // One agent's keys differ in trade date and time only, and the newest sorts first.
                    int order = string.CompareOrdinal(last.RowKey, row.RowKey);
                    if (order < 0)
                    {
                        return false;
                    }

                    if (order > 0)
                    {
                        actions.Add(new(TableTransactionActionType.Delete, last, last.ETag));
                    }
                }
            }

            if (await _tables.ReportedPrices.TrySubmitAsync(actions, cancellationToken))
            {
                return true;
            }
        }

        throw new InvalidOperationException($"A price report on {report.Instrument} lost {MaxAttempts} races in a row.");
    }

    // The agent's stored report. When its own row names none that exists, every row of the agent is looked up by its key.
    private async Task<IReadOnlyList<TableEntity>> LastAsync(TableEntity reporter, CancellationToken cancellationToken)
    {
        if (Values.TryRead<string>(reporter, ReportedPriceEntities.ToReporter, out string? row)
            && await _tables.ReportedPrices.GetAsync(reporter.PartitionKey, row, cancellationToken) is { } last)
        {
            return [last];
        }

        List<TableEntity> all = await _tables.ReportedPrices.QueryRangeAsync(
            reporter.PartitionKey, StorageKeys.ReportedPricePrefix, StorageKeys.PrefixEnd(StorageKeys.ReportedPricePrefix), cancellationToken);
        return [.. all.Where(r => StorageKeys.IsReportedPriceRowOf(r.RowKey, reporter.RowKey))];
    }

    public async Task<IReadOnlyList<StoredReportedPrice>> ListNewestAsync(InstrumentRef instrument, int limit, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await _tables.ReportedPrices.TakeRangeAsync(
            StorageKeys.InstrumentPartition(instrument),
            StorageKeys.ReportedPricePrefix,
            StorageKeys.PrefixEnd(StorageKeys.ReportedPricePrefix),
            limit,
            cancellationToken);
        return
        [
            .. rows.Select(row => Values.TryRead<ReportedPrice>(row, ReportedPriceEntities.ToReport, out ReportedPrice? report)
                ? new StoredReportedPrice(report.AgentId.ToString(), report)
                : new StoredReportedPrice(row.RowKey[(row.RowKey.LastIndexOf(':') + 1)..], null, nameof(InvalidDataException))),
        ];
    }
}
