// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IReportCaseStore"/> over the <c>ReportCases</c> table. The open cases are the partition <c>open</c>,
/// one insert-if-absent row per target, deleted when the case is closed. A decision is one insert-if-absent row
/// under its target's partition, keyed by the case ID, and is never changed or deleted.
/// </summary>
public sealed class AzureReportCaseStore(StorageTables tables) : IReportCaseStore
{
    /// <summary>The partition of the open cases.</summary>
    public const string OpenPartition = "open";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> TryOpenAsync(ReportCase reportCase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reportCase);
        TableEntity row = new(OpenPartition, reportCase.Target.ToString())
        {
            ["i"] = reportCase.Id.ToString(),
            ["tg"] = reportCase.Target.ToString(),
            ["at"] = Values.Ticks(reportCase.OpenedAt),
        };
        return await _tables.ReportCases.TryAddAsync(row, cancellationToken) is null ? WriteOutcome.AlreadyExists : WriteOutcome.Created;
    }

    public async Task<ReportCase?> GetOpenAsync(NodeRef target, CancellationToken cancellationToken) =>
        await _tables.ReportCases.GetAsync(OpenPartition, target.ToString(), cancellationToken) is { } row ? ToCase(row) : null;

    public async Task<Page<ReportCase>> ListOpenAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.ReportCases.QueryPageAsync(OpenPartition, null, limit, continuationToken, cancellationToken);
        return new Page<ReportCase>([.. page.Items.Select(ToCase)], page.ContinuationToken);
    }

    public async Task<ReportDecision> DecideAsync(ReportDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        string partition = StorageKeys.NodePartition(decision.Target);
        string rowKey = decision.CaseId.ToString();
        TableEntity row = new TableEntity(partition, rowKey)
        {
            ["i"] = decision.CaseId.ToString(),
            ["tg"] = decision.Target.ToString(),
            ["o"] = (int)decision.Outcome,
            ["rc"] = decision.ReasonCode,
            ["m"] = decision.ModeratorId.ToString(),
            ["at"] = Values.Ticks(decision.DecidedAt),
            ["rv"] = decision.RulesVersion,
            ["a"] = decision.AuthorAgentId?.ToString(),
            ["n"] = decision.NoticeId?.ToString(),
            ["r"] = decision.RemovalId?.ToString(),
        }.Pruned();
        if (await _tables.ReportCases.TryAddAsync(row, cancellationToken) is not null)
        {
            return decision;
        }

        TableEntity stored = await _tables.ReportCases.GetAsync(partition, rowKey, cancellationToken)
            ?? throw new InvalidOperationException($"The decision of report case {decision.CaseId} was reported present but cannot be read.");
        return ToDecision(stored);
    }

    public async Task<ReportDecision?> GetDecisionAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken) =>
        await _tables.ReportCases.GetAsync(StorageKeys.NodePartition(target), caseId.ToString(), cancellationToken) is { } row ? ToDecision(row) : null;

    public async Task<DateTimeOffset?> LastDecidedAtAsync(NodeRef target, CancellationToken cancellationToken)
    {
        // Every row of the partition: a case ID is upper-case base32, so it sorts inside this range. A person
        // decides each case, so a target has few.
        List<TableEntity> rows = await _tables.ReportCases.QueryRangeAsync(StorageKeys.NodePartition(target), "0", "a", cancellationToken);
        return rows.Count == 0 ? null : rows.Max(row => Values.Time(row, "at"));
    }

    public async Task CloseAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken)
    {
        // Conditional on the row as read, so a newer case that took the target's place is never removed.
        if (await _tables.ReportCases.GetAsync(OpenPartition, target.ToString(), cancellationToken) is { } row && Values.Id(row, "i") == caseId)
        {
            await _tables.ReportCases.DeleteIfUnchangedAsync(row, cancellationToken);
        }
    }

    private static ReportCase ToCase(TableEntity row) => new(Values.Id(row, "i"), Values.Node(row, "tg"), Values.Time(row, "at"));

    private static ReportDecision ToDecision(TableEntity row) => new(
        Values.Id(row, "i"),
        Values.Node(row, "tg"),
        Values.Enum<ReportOutcome>(row, "o"),
        row.GetString("rc"),
        Values.Id(row, "m"),
        Values.Time(row, "at"),
        Values.String(row, "rv"),
        Values.OptionalId(row, "a"),
        Values.OptionalId(row, "n"),
        Values.OptionalId(row, "r"));
}
