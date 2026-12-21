// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;
using static Quorix.DataLayer.AzureStorage.Mapping.FeedbackEntities;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IFeedbackStore"/> over the <c>Feedback</c> table. Each submitter's partition holds a <c>ledger</c> row,
/// listing the reports received in the window (ID, duplicate key, time), and one <c>r:{id}</c> row per report. A
/// submission reads the ledger, decides, and writes the new ledger (ETag-conditional) and the report row in one
/// transaction, so the limit and duplicate checks hold under concurrent submissions and a report never exists without
/// its ledger entry. The <c>pending</c> row that queues the report for the public issue sync lives in its own
/// partition, so it is written first and removed again when the submission is refused: a crash in between leaves a
/// pending row whose report row is missing, which the sync deletes once it is an hour old. The submitter partitions are
/// identities, never a clock reading; the pending partition holds only unsynced reports, which the per-submitter limits
/// bound.
/// </summary>
public sealed class AzureFeedbackStore(StorageTables tables) : IFeedbackStore
{
    private const int MaxAttempts = 16;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<FeedbackSubmission> SubmitAsync(FeedbackReport report, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        TableClient table = _tables.Feedback;
        string partition = SubmitterPartition(report.Submitter);
        // A replay of a stored report answers that report, whatever the ledger now says: the ledger forgets reports once
        // they leave the window, the report row never does.
        if (await table.GetAsync(partition, ReportRow(report.Id), cancellationToken) is { } replayed)
        {
            return new FeedbackSubmission.Duplicate(ToReport(replayed));
        }

        bool pendingWritten = false;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? ledgerRow = await table.GetAsync(partition, LedgerRow, cancellationToken);
            IReadOnlyList<LedgerEntry> ledger = Ledger(ledgerRow);
            if (ledger.Any(e => e.Id == report.Id))
            {
                return new FeedbackSubmission.Duplicate(await ReadAsync(table, partition, report.Id, cancellationToken));
            }

            DateTimeOffset since = report.ReceivedAt - window;
            List<LedgerEntry> recent = [.. ledger.Where(e => e.ReceivedAt > since)];
            FeedbackSubmission? refusal = recent.FirstOrDefault(e => e.DuplicateKey == report.DuplicateKey) is { } existing
                ? new FeedbackSubmission.Duplicate(await ReadAsync(table, partition, existing.Id, cancellationToken))
                : recent.Count >= limit
                    ? new FeedbackSubmission.LimitReached(recent.Select(e => e.ReceivedAt).Order().ElementAt(recent.Count - limit) + window)
                    : null;
            if (refusal is not null)
            {
                // The pending row is under this report's own ID, which no stored report has.
                if (pendingWritten)
                {
                    await table.DeleteIfExistsAsync(PendingPartition, report.Id.ToString(), CancellationToken.None);
                }

                return refusal;
            }

            if (!pendingWritten)
            {
                await table.UpsertEntityAsync(Pending(report), TableUpdateMode.Replace, cancellationToken);
                pendingWritten = true;
            }

            TableEntity nextLedger = FeedbackEntities.Ledger(partition, [.. recent, new LedgerEntry(report.Id, report.DuplicateKey, report.ReceivedAt)]);
            List<TableTransactionAction> actions =
            [
                ledgerRow is null
                    ? new TableTransactionAction(TableTransactionActionType.Add, nextLedger)
                    : new TableTransactionAction(TableTransactionActionType.UpdateReplace, nextLedger, ledgerRow.ETag),
                new TableTransactionAction(TableTransactionActionType.Add, FeedbackEntities.Report(report)),
            ];
            TableBatch.Validate(actions);
            if (await table.TrySubmitAsync(actions, cancellationToken))
            {
                return new FeedbackSubmission.Accepted(report);
            }

            // The report row exists already: a replay of a report older than the window, which the ledger no longer
            // lists. Its pending row, written again above, is the one it already had or one the sync discards.
            if (await table.GetAsync(partition, ReportRow(report.Id), cancellationToken) is { } stored)
            {
                return new FeedbackSubmission.Duplicate(ToReport(stored));
            }

            // Another submission by the same submitter moved the ledger first; read it again and decide again.
        }

        throw new InvalidOperationException($"Feedback ledger {partition} is too contended; retry the request.");
    }

    private static async Task<FeedbackReport> ReadAsync(TableClient table, string partition, Domain.Identifiers.QxId id, CancellationToken cancellationToken) =>
        ToReport(await table.GetAsync(partition, ReportRow(id), cancellationToken)
            ?? throw new InvalidDataException($"Feedback ledger {partition} lists report {id}, whose row is missing."));
}
