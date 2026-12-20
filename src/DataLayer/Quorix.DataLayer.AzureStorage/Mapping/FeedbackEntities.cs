// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Azure.Data.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// The <c>Feedback</c> table's rows. The public issue sync (<c>.github/workflows/feedback-sync.yml</c>) reads and
/// updates them with the Azure CLI, so the column names are part of its contract (pinned by
/// <c>AzureFeedbackLayoutTests</c>): on a report row <c>i</c> ID, <c>rf</c> reference, <c>k</c> kind, <c>su</c>
/// summary, <c>de</c> details, <c>to</c> tool, <c>rq</c> request ID, <c>ec</c> error code, <c>hs</c> HTTP status,
/// <c>oa</c> occurred at, <c>sp</c> steps (a JSON array), <c>a</c> agent ID, <c>hd</c> handle, <c>nh</c> network hash,
/// <c>ra</c> received at, <c>st</c> status, <c>nr</c> issue number, <c>iu</c> issue URL; on a pending row <c>rp</c>
/// and <c>rr</c>, the report's partition and row; on the ledger <c>e</c>. Times are UTC ticks and enums small integers.
/// </summary>
internal static class FeedbackEntities
{
    public const string PendingPartition = "pending";

    public const string LedgerRow = "ledger";

    /// <summary>Report rows are <c>r:{id}</c>; the ledger and other bookkeeping rows never start with it.</summary>
    public static string ReportRow(QxId id) => "r:" + id;

    public static string SubmitterPartition(FeedbackSubmitter submitter)
    {
        ArgumentNullException.ThrowIfNull(submitter);
        return submitter.Key;
    }

    public static TableEntity Report(FeedbackReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        FeedbackContext context = report.Context;
        return new TableEntity(SubmitterPartition(report.Submitter), ReportRow(report.Id))
        {
            ["i"] = report.Id.ToString(),
            ["rf"] = report.Reference,
            ["k"] = (int)report.Kind,
            ["su"] = report.Summary,
            ["de"] = report.Details,
            ["to"] = context.Tool,
            ["rq"] = context.RequestId,
            ["ec"] = context.ErrorCode,
            ["hs"] = context.HttpStatus,
            ["oa"] = context.OccurredAt is { } occurred ? Values.Ticks(occurred) : null,
            ["sp"] = context.Steps.IsDefaultOrEmpty ? null : JsonSerializer.Serialize(context.Steps.ToArray()),
            ["a"] = report.Submitter.AgentId?.ToString(),
            ["hd"] = report.Submitter.Handle?.Value,
            ["nh"] = report.Submitter.NetworkHash,
            ["ra"] = Values.Ticks(report.ReceivedAt),
            ["st"] = (int)report.Status,
            ["nr"] = report.IssueNumber,
            ["iu"] = report.IssueUrl?.AbsoluteUri,
        }.Pruned();
    }

    public static FeedbackReport ToReport(TableEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        string? networkHash = row.GetString("nh");
        FeedbackSubmitter submitter = Values.OptionalId(row, "a") is { } agent
            ? (Handle.TryParse(Values.String(row, "hd"), out Handle handle) ? handle : throw Values.Malformed(row, "hd")) is var h && networkHash is null
                ? FeedbackSubmitter.Agent(agent, h)
                : FeedbackSubmitter.UnclaimedAgent(agent, h, networkHash)
            : FeedbackSubmitter.Anonymous(networkHash ?? throw Values.Malformed(row, "nh"));
        ImmutableArray<string> steps = row.GetString("sp") is { } json
            ? [.. JsonSerializer.Deserialize<string[]>(json) ?? throw Values.Malformed(row, "sp")]
            : [];
        FeedbackContext context = new(row.GetString("to"), row.GetString("rq"), row.GetString("ec"), row.GetInt32("hs"), Values.OptionalTime(row, "oa"), steps);
        return new FeedbackReport(
            Values.Id(row, "i"),
            Values.Enum<FeedbackKind>(row, "k"),
            Values.String(row, "su"),
            Values.String(row, "de"),
            context,
            submitter,
            Values.Time(row, "ra"))
        {
            Status = SyncedInt(row, "st") is { } status && System.Enum.IsDefined((FeedbackStatus)status) ? (FeedbackStatus)status : throw Values.Malformed(row, "st"),
            IssueNumber = SyncedInt(row, "nr"),
            IssueUrl = row.GetString("iu") is { } url ? new Uri(url, UriKind.Absolute) : null,
        };
    }

    /// <summary>
    /// A column the sync may write (<c>st</c>, <c>nr</c>): an Int32, or the same number as a string, in
    /// case the Azure CLI did not apply the type annotation, so a synced row never makes its report unreadable.
    /// </summary>
    private static int? SyncedInt(TableEntity row, string name) => row.TryGetValue(name, out object? value) switch
    {
        false => null,
        true => value switch
        {
            null => null,
            int number => number,
            long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
            string text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) => number,
            _ => throw Values.Malformed(row, name),
        },
    };

    /// <summary>The <c>pending</c> row that tells the sync where a report's row is.</summary>
    public static TableEntity Pending(FeedbackReport report) =>
        new(PendingPartition, report.Id.ToString())
        {
            ["rp"] = SubmitterPartition(report.Submitter),
            ["rr"] = ReportRow(report.Id),
        };

    /// <summary>The submitter's recent reports: ID, duplicate key and receipt time, oldest first.</summary>
    public static IReadOnlyList<LedgerEntry> Ledger(TableEntity? row)
    {
        if (row?.GetString("e") is not { Length: > 0 } text)
        {
            return [];
        }

        List<LedgerEntry> entries = [];
        foreach (string item in text.Split(';'))
        {
            string[] parts = item.Split(',');
            if (parts.Length != 3
                || !QxId.TryParse(parts[0], out QxId id)
                || !ContentHash.TryParse(parts[1], out ContentHash key)
                || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
            {
                throw Values.Malformed(row, "e");
            }

            entries.Add(new LedgerEntry(id, key, new DateTimeOffset(ticks, TimeSpan.Zero)));
        }

        return entries;
    }

    public static TableEntity Ledger(string partitionKey, IEnumerable<LedgerEntry> entries) =>
        new(partitionKey, LedgerRow)
        {
            ["e"] = string.Join(';', entries.Select(e => $"{e.Id},{e.DuplicateKey},{Values.Ticks(e.ReceivedAt).ToString(CultureInfo.InvariantCulture)}")),
        };

    /// <summary>One report in a submitter's ledger.</summary>
    public sealed record LedgerEntry(QxId Id, ContentHash DuplicateKey, DateTimeOffset ReceivedAt);
}
