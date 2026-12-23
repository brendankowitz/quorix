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
/// one row per target that counts its attached reports and keeps the newest of their IDs, replaced on condition of
/// its ETag when a report is attached, and deleted or replaced by a successor case when the case is closed. A decision is one insert-if-absent row
/// under its target's partition, keyed by the case ID, and is never changed or deleted.
/// </summary>
public sealed class AzureReportCaseStore(StorageTables tables) : IReportCaseStore
{
    /// <summary>The partition of the open cases.</summary>
    public const string OpenPartition = "open";

    /// <summary>The partition of the one row (<c>linked</c>) that says the rebuild job has linked every earlier report. No node ID is spelled like it.</summary>
    public const string StatePartition = "state";

    private const string LinkedRow = "linked";

    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<ReportCase> AttachAsync(NodeRef target, QxId reportId, DateTimeOffset attachedAt, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? row = await _tables.ReportCases.GetAsync(OpenPartition, target.ToString(), cancellationToken);
            if (row is null)
            {
                ReportCase opened = ReportCase.Open(target, reportId, attachedAt);
                if (await _tables.ReportCases.TryAddAsync(ToRow(opened), cancellationToken) is not null)
                {
                    return opened;
                }

                continue;
            }

            ReportCase open = ToCase(row);
            ReportCase next = open.Attach(reportId, attachedAt);
            if (ReferenceEquals(next, open)
                || (await _tables.ReportCases.TryReplaceAsync(ToRow(next), row.Token(), cancellationToken)).Status == ConditionalWriteStatus.Updated)
            {
                return next;
            }
        }

        throw new InvalidOperationException($"The open report case of {target} kept changing; the report was not attached and can be filed again.");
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
            ["cr"] = decision.Revision,
            ["sv"] = decision.Version,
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

    public async Task CloseAsync(ReportDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // Conditional on the row as read, so a report attached meanwhile is never lost and a newer case never removed.
            if (await _tables.ReportCases.GetAsync(OpenPartition, decision.Target.ToString(), cancellationToken) is not { } row)
            {
                return;
            }

            ReportCase open = ToCase(row);
            ReportCase? next = open.AfterDecision(decision.CaseId, decision.Revision, decision.Outcome == ReportOutcome.Removed);
            if (ReferenceEquals(next, open))
            {
                return;
            }

            ConditionalWriteStatus status = next is null
                ? await _tables.ReportCases.TryDeleteAsync(row, cancellationToken)
                : (await _tables.ReportCases.TryReplaceAsync(ToRow(next), row.Token(), cancellationToken)).Status;
            if (status != ConditionalWriteStatus.PreconditionFailed)
            {
                return;
            }
        }

        throw new InvalidOperationException($"The open report case of {decision.Target} kept changing; it is still open and the decision can be sent again.");
    }

    public async Task<bool> TryReplaceOpenAsync(ReportCase? read, ReportCase replacement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (read is null)
        {
            return await _tables.ReportCases.TryAddAsync(ToRow(replacement), cancellationToken) is not null;
        }

        return await _tables.ReportCases.GetAsync(OpenPartition, replacement.Target.ToString(), cancellationToken) is { } row
            && ToCase(row) == read
            && (await _tables.ReportCases.TryReplaceAsync(ToRow(replacement), row.Token(), cancellationToken)).Status == ConditionalWriteStatus.Updated;
    }

    public async Task<bool> AllLinkedAsync(CancellationToken cancellationToken) =>
        await _tables.ReportCases.GetAsync(StatePartition, LinkedRow, cancellationToken) is not null;

    // An insert that finds the row there has nothing to add.
    public Task MarkAllLinkedAsync(CancellationToken cancellationToken) =>
        _tables.ReportCases.TryAddAsync(new TableEntity(StatePartition, LinkedRow), cancellationToken);

    // "n" is absent on a row written before reports were attached: such a case has no linked reports yet.
    private static TableEntity ToRow(ReportCase open) => new(OpenPartition, open.Target.ToString())
    {
        ["i"] = open.Id.ToString(),
        ["tg"] = open.Target.ToString(),
        ["at"] = Values.Ticks(open.OpenedAt),
        ["n"] = open.Reports,
        ["rp"] = string.Join(',', open.Attached.Select(a => $"{a.Id}:{Values.Ticks(a.AttachedAt)}")),
        ["u"] = !open.Linked,
    };

    private static ReportCase ToCase(TableEntity row) => new(Values.Id(row, "i"), Values.Node(row, "tg"), Values.Time(row, "at"))
    {
        Reports = row.GetInt32("n") ?? 0,
        Attached = [.. (row.GetString("rp") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(ToAttached)],
        Linked = row.GetInt32("n") is not null && row.GetBoolean("u") != true,
    };

    private static AttachedReport ToAttached(string entry)
    {
        string[] parts = entry.Split(':');
        return parts.Length == 2 && long.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long ticks)
            ? new AttachedReport(QxId.Parse(parts[0]), new DateTimeOffset(ticks, TimeSpan.Zero))
            : throw new InvalidDataException("An open report case holds an attached report that cannot be read.");
    }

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
        Values.OptionalId(row, "r"))
    {
        Revision = row.GetInt32("cr") ?? 0,
        Version = row.GetInt32("sv"),
    };
}
