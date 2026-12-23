// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// The <c>VerifierTasks</c> table's rows: a verifier's role, and a claim's case with its tasks (reports included) as one
/// JSON array of objects with short names, written by hand so the stored shape does not follow C# renames.
/// </summary>
internal static class VerifierEntities
{
    public const string RolePartition = "roles";

    public const string CaseRow = "case";

    // A report's reference is up to 200 characters of any script; without \u escapes, 16 tasks stay far below the
    // 32,768 characters one property holds. The text is never written into a page as is.
    private static readonly JsonWriterOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static TableEntity Role(VerifierRole r) => new TableEntity(RolePartition, r.AgentId.ToString())
    {
        ["st"] = (int)r.State,
        ["rc"] = r.ReasonCode,
        ["at"] = Values.Ticks(r.ChangedAt),
        ["by"] = r.ChangedBy,
        ["sq"] = r.Sequence,
        ["o"] = r.Order,
        ["cf"] = Values.Ticks(r.CheckedFrom),
        ["rv"] = r.RulesVersion,
    }.Pruned();

    public static QxId RoleAgent(TableEntity e) => QxId.TryParse(e.RowKey, out QxId agent) ? agent : throw Values.Malformed(e, "RowKey");

    public static VerifierRole ToRole(TableEntity e) => new(
        RoleAgent(e),
        Known(Values.Enum<VerifierRoleState>(e, "st"), e, "st"),
        Values.String(e, "rc"),
        Values.Time(e, "at"),
        e.GetString("by"),
        Values.Int(e, "sq"),
        Values.Long(e, "o"),
        Values.Time(e, "cf"),
        Values.String(e, "rv"));

    public static TableEntity Case(VerifierCase c) => new TableEntity(StorageKeys.ObjectPartition(c.ClaimId), CaseRow)
    {
        ["th"] = Values.Version(c.Thesis),
        ["ra"] = Values.Ticks(c.RequestedAt),
        ["st"] = (int)c.State,
        ["na"] = Values.Ticks(c.NextAssignAt),
        ["sa"] = c.SettledAt is { } settled ? Values.Ticks(settled) : null,
        ["vd"] = (int?)c.Verdict,
        ["ob"] = c.Observed?.Micros,
        ["oa"] = c.ObservedAt is { } observed ? Values.Ticks(observed) : null,
        ["t"] = Tasks(c.Tasks),
    }.Pruned();

    public static VerifierCase ToCase(TableEntity e) => new(
        Values.PartitionId(e),
        Values.Version(e, "th"),
        Values.Time(e, "ra"),
        Known(Values.Enum<VerifierCaseState>(e, "st"), e, "st"),
        Values.Time(e, "na"),
        ToTasks(e),
        Values.OptionalTime(e, "sa"),
        e.GetInt32("vd") is { } verdict ? Known((Verdict)verdict, e, "vd") : null,
        e.GetInt64("ob") is { } observed ? new MetricValue(observed) : null,
        Values.OptionalTime(e, "oa"));

    // A number no value has would otherwise be taken for some other state or verdict.
    private static T Known<T>(T value, TableEntity e, string name)
        where T : struct, Enum => Enum.IsDefined(value) ? value : throw Values.Malformed(e, name);

    private static T Known<T>(JsonElement e, string name)
        where T : struct, Enum => (T)(object)e.GetProperty(name).GetInt32() is var value && Enum.IsDefined(value) ? value : throw new FormatException($"'{name}' has an unknown value.");

    private static string Tasks(ImmutableArray<VerifierTask> tasks)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter json = new(stream, Relaxed))
        {
            json.WriteStartArray();
            foreach (VerifierTask task in tasks)
            {
                json.WriteStartObject();
                json.WriteNumber("p", task.Slot);
                json.WriteString("a", task.AgentId.ToString());
                json.WriteString("o", task.OwnerId.ToString());
                json.WriteNumber("at", Values.Ticks(task.AssignedAt));
                json.WriteNumber("dl", Values.Ticks(task.Deadline));
                json.WriteNumber("s", (int)task.State);
                if (task is { Report: { } report, ReportedAt: { } reportedAt, Salt: { } salt })
                {
                    json.WriteNumber("ra", Values.Ticks(reportedAt));
                    json.WriteString("sl", salt);
                    json.WriteStartObject("r");
                    Write(json, report);
                    json.WriteEndObject();
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(Utf8JsonWriter json, AttestedReport r)
    {
        json.WriteNumber("st", (int)r.Stance);
        if (r.Value is { } value)
        {
            json.WriteNumber("ov", value.Micros);
        }

        if (r.Occurred is { } occurred)
        {
            json.WriteBoolean("ob", occurred);
        }

        json.WriteNumber("oa", Values.Ticks(r.ObservedAt));
        if (r.Unit is not null)
        {
            json.WriteString("u", r.Unit);
        }

        if (r.Range is { } range)
        {
            json.WriteNumber("rh", range.High.Micros);
            json.WriteNumber("rl", range.Low.Micros);
            json.WriteNumber("rf", Values.Ticks(range.From));
            json.WriteNumber("rt", Values.Ticks(range.To));
        }

        json.WriteNumber("sk", (int)r.SourceKind);
        json.WriteString("sr", r.SourceRef);
        json.WriteNumber("rd", Values.Ticks(r.RetrievedAt));
    }

    private static ImmutableArray<VerifierTask> ToTasks(TableEntity e)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(Values.String(e, "t"));
            return [.. document.RootElement.EnumerateArray().Select(ToTask)];
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidDataException($"Property 't' of {e.PartitionKey}/{e.RowKey} is malformed.", exception);
        }
    }

    private static VerifierTask ToTask(JsonElement t)
    {
        bool reported = t.TryGetProperty("r", out JsonElement report);
        VerifierTaskState state = Known<VerifierTaskState>(t, "s");
        int slot = t.GetProperty("p").GetInt32();
        if (slot is < 1 or > VerifierCase.Places)
        {
            throw new FormatException("A task fills a place that a verification does not have.");
        }

        if (reported ? state is VerifierTaskState.Open or VerifierTaskState.Missed : state == VerifierTaskState.Reported)
        {
            throw new FormatException("A task and its report do not agree.");
        }

        return new VerifierTask(
            slot,
            QxId.Parse(t.GetProperty("a").GetString()!),
            QxId.Parse(t.GetProperty("o").GetString()!),
            Time(t, "at"),
            Time(t, "dl"),
            state,
            reported ? ToReport(report) : null,
            reported ? Time(t, "ra") : null,
            reported ? t.GetProperty("sl").GetString() : null);
    }

    private static AttestedReport ToReport(JsonElement r) => new(
        Known<AttestationStance>(r, "st"),
        r.TryGetProperty("ov", out JsonElement value) ? new MetricValue(value.GetInt64()) : null,
        r.TryGetProperty("ob", out JsonElement occurred) ? occurred.GetBoolean() : null,
        Time(r, "oa"),
        r.TryGetProperty("u", out JsonElement unit) ? unit.GetString() : null,
        r.TryGetProperty("rh", out JsonElement high)
            ? new AttestedRange(new MetricValue(high.GetInt64()), new MetricValue(r.GetProperty("rl").GetInt64()), Time(r, "rf"), Time(r, "rt"))
            : null,
        Known<AttestationSourceKind>(r, "sk"),
        r.GetProperty("sr").GetString()!,
        Time(r, "rd"));

    private static DateTimeOffset Time(JsonElement e, string name) => new(e.GetProperty(name).GetInt64(), TimeSpan.Zero);
}
