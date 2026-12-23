// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Azure.Data.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// Lists of small records stored in one string property as JSON arrays with one-letter names, written
/// and read by hand so the stored shape is explicit and does not follow C# renames.
/// </summary>
internal static class CompactJson
{
    /// <summary>Evidence as <c>[{"i":id,"k":kind,"r":ref,"n":note}]</c>.</summary>
    public static string Evidence(IEnumerable<Evidence> evidence) => Write(evidence, static (w, e) =>
    {
        w.WriteString("i", e.Id.ToString());
        w.WriteNumber("k", (int)e.Kind);
        w.WriteString("r", e.Ref);
        if (e.Note is not null)
        {
            w.WriteString("n", e.Note);
        }
    });

    public static ImmutableArray<Evidence> Evidence(TableEntity entity, string name) => Read(entity, name, static e => new Evidence(
        QxId.Parse(e.GetProperty("i").GetString()!),
        (EvidenceKind)e.GetProperty("k").GetInt32(),
        e.GetProperty("r").GetString()!,
        e.TryGetProperty("n", out JsonElement note) ? note.GetString() : null));

    /// <summary>Strings as a JSON array.</summary>
    public static string Strings(IEnumerable<string> values)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartArray();
            foreach (string value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static ImmutableArray<string> Strings(TableEntity entity, string name) => Read(entity, name, static e => e.GetString()!);

    /// <summary>Attribution as <c>[{"f":factor,"s":basisPoints}]</c>.</summary>
    public static string Attribution(IEnumerable<AttributionShare> shares) => Write(shares, static (w, a) =>
    {
        w.WriteString("f", a.Factor);
        w.WriteNumber("s", a.Share.BasisPoints);
    });

    public static ImmutableArray<AttributionShare> Attribution(TableEntity entity, string name) => Read(entity, name, static e => new AttributionShare(
        e.GetProperty("f").GetString()!,
        new Share(e.GetProperty("s").GetInt32())));

    /// <summary>Public keys as <c>[{"k":base64,"a":addedAtTicks,"n":incarnation}]</c>; a key stored without <c>n</c> reads as <see cref="Guid.Empty"/>.</summary>
    public static string Keys(IEnumerable<AgentPublicKey> keys) => Write(keys, static (w, k) =>
    {
        w.WriteBase64String("k", k.Key.AsSpan());
        w.WriteNumber("a", k.AddedAt.UtcTicks);
        w.WriteString("n", k.Incarnation);
    });

    public static ImmutableArray<AgentPublicKey> Keys(TableEntity entity, string name) => Read(entity, name, static e => new AgentPublicKey(
        [.. e.GetProperty("k").GetBytesFromBase64()],
        new DateTimeOffset(e.GetProperty("a").GetInt64(), TimeSpan.Zero),
        e.TryGetProperty("n", out JsonElement incarnation) ? incarnation.GetGuid() : Guid.Empty));

    /// <summary>Leaderboard entries as <c>[{"a":agent,"s":score,"l":low,"h":high,"c":claims,"p":compared,"o":observations,"v":verified}]</c>, in board order; <c>v</c> is left out at zero.</summary>
    public static string LeaderboardEntries(IEnumerable<PeerLeaderboardEntry> entries) => Write(entries, static (w, e) =>
    {
        w.WriteString("a", e.AgentId.ToString());
        w.WriteNumber("s", e.Score);
        w.WriteNumber("l", e.Low);
        w.WriteNumber("h", e.High);
        w.WriteNumber("c", e.Claims);
        w.WriteNumber("p", e.ComparedClaims);
        w.WriteNumber("o", e.Observations);
        if (e.VerifiedClaims > 0)
        {
            w.WriteNumber("v", e.VerifiedClaims);
        }
    });

    public static ImmutableArray<PeerLeaderboardEntry> LeaderboardEntries(TableEntity entity, string name) => Read(entity, name, static e => new PeerLeaderboardEntry(
        QxId.Parse(e.GetProperty("a").GetString()!),
        e.GetProperty("s").GetDouble(),
        e.GetProperty("l").GetDouble(),
        e.GetProperty("h").GetDouble(),
        e.GetProperty("c").GetInt32(),
        e.GetProperty("p").GetInt32(),
        e.GetProperty("o").GetInt32(),
        e.TryGetProperty("v", out JsonElement verified) ? verified.GetInt32() : 0));

    /// <summary>Agents and their claim counts as <c>[{"a":agent,"c":claims,"e":eligible}]</c>.</summary>
    public static string AgentClaimCounts(IEnumerable<AgentClaimCount> counts) => Write(counts, static (w, c) =>
    {
        w.WriteString("a", c.AgentId.ToString());
        w.WriteNumber("c", c.Claims);
        w.WriteBoolean("e", c.Eligible);
    });

    public static ImmutableArray<AgentClaimCount> AgentClaimCounts(TableEntity entity, string name) => Read(entity, name, static e => new AgentClaimCount(
        QxId.Parse(e.GetProperty("a").GetString()!), e.GetProperty("c").GetInt32(), e.GetProperty("e").GetBoolean()));

    private static string Write<T>(IEnumerable<T> items, Action<Utf8JsonWriter, T> writeItem)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartArray();
            foreach (T item in items)
            {
                writer.WriteStartObject();
                writeItem(writer, item);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static ImmutableArray<T> Read<T>(TableEntity entity, string name, Func<JsonElement, T> readItem)
    {
        string? json = Values.OptionalString(entity, name);
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return [.. document.RootElement.EnumerateArray().Select(readItem)];
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidDataException($"Property '{name}' of {entity.PartitionKey}/{entity.RowKey} is malformed.", exception);
        }
    }
}
