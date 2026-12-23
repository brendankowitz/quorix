// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Azure.Data.Tables;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// Reading and writing entity property values. Times are stored as UTC ticks (exact, unlike the service's
/// DateTime type), enums as small integers, IDs in their 13-character form. A required property that is
/// missing or malformed is a data fault and throws <see cref="InvalidDataException"/>.
/// </summary>
internal static class Values
{
    public static long Ticks(DateTimeOffset at) => at.UtcTicks;

    /// <summary>Removes properties set to null, so an absent optional value is an absent property.</summary>
    public static TableEntity Pruned(this TableEntity entity)
    {
        foreach (string key in entity.Keys.Where(k => entity[k] is null).ToList())
        {
            entity.Remove(key);
        }

        return entity;
    }

    /// <summary>
    /// Reads a derived row; false when it is absent, or a property it needs is missing or malformed. What is derived can
    /// be computed again, so there that is damage to report or repair, not a fault that stops the reader.
    /// </summary>
    public static bool TryRead<T>(TableEntity? entity, Func<TableEntity, T> read, [MaybeNullWhen(false)] out T value)
    {
        value = default;
        try
        {
            if (entity is not null)
            {
                value = read(entity);
            }

            return entity is not null;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            // InvalidOperationException is the SDK's answer to a property of another type.
            return false;
        }
    }

    /// <summary>The ID that is the entity's partition key.</summary>
    public static QxId PartitionId(TableEntity entity) =>
        QxId.TryParse(entity.PartitionKey, out QxId id) ? id : throw new InvalidDataException($"Partition key {entity.PartitionKey} is not an ID.");

    /// <summary>The version number of a <c>v:{n}</c> row key.</summary>
    public static int RowVersion(TableEntity entity) =>
        entity.RowKey.StartsWith("v:", StringComparison.Ordinal)
        && int.TryParse(entity.RowKey.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            ? version
            : throw new InvalidDataException($"Row key {entity.RowKey} is not a version row.");

    /// <summary>
    /// A listing row's ListedAt: the service Timestamp of its insert-only write, so it never moves once the
    /// row is visible. Service time, not the application's clock; the digest's settle time absorbs the skew.
    /// An instrument listing entry written again by a restore carries its original time in <c>lt</c> instead.
    /// </summary>
    public static DateTimeOffset ListedAt(TableEntity entity) =>
        OptionalTime(entity, "lt")
        ?? entity.Timestamp
        ?? throw new InvalidOperationException($"The table service returned row {entity.RowKey} without a Timestamp.");

    public static DateTimeOffset Time(TableEntity entity, string name) => OptionalTime(entity, name) ?? throw Missing(entity, name);

    /// <summary>A stored time. Ticks that are no time are malformed, like a property of another type.</summary>
    public static DateTimeOffset? OptionalTime(TableEntity entity, string name) =>
        OptionalLong(entity, name) switch
        {
            null => null,
            long ticks when ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks => new DateTimeOffset(ticks, TimeSpan.Zero),
            _ => throw Malformed(entity, name),
        };

    public static string? OptionalString(TableEntity entity, string name) => Typed(entity, name, static (e, n) => e.GetString(n));

    public static long? OptionalLong(TableEntity entity, string name) => Typed(entity, name, static (e, n) => e.GetInt64(n));

    public static int? OptionalInt(TableEntity entity, string name) => Typed(entity, name, static (e, n) => e.GetInt32(n));

    public static bool? OptionalBool(TableEntity entity, string name) => Typed(entity, name, static (e, n) => e.GetBoolean(n));

    public static double? OptionalDouble(TableEntity entity, string name) => Typed(entity, name, static (e, n) => e.GetDouble(n));

    public static string String(TableEntity entity, string name) => OptionalString(entity, name) ?? throw Missing(entity, name);

    public static long Long(TableEntity entity, string name) => OptionalLong(entity, name) ?? throw Missing(entity, name);

    public static int Int(TableEntity entity, string name) => OptionalInt(entity, name) ?? throw Missing(entity, name);

    /// <summary>The most a <see cref="Count"/> can say: far above what a claim or an agent can gather, and the sum of twenty still fits an <see cref="int"/>.</summary>
    public const int MaxCount = 100_000_000;

    /// <summary>A stored count. One that nothing can have counted is malformed, so what adds or compares counts cannot overflow.</summary>
    public static int Count(TableEntity entity, string name) =>
        Int(entity, name) is >= 0 and <= MaxCount and int count ? count : throw Malformed(entity, name);

    public static byte[] Bytes(TableEntity entity, string name) => Typed(entity, name, static (e, n) => e.GetBinary(n)) ?? throw Missing(entity, name);

    public static bool Bool(TableEntity entity, string name) => OptionalBool(entity, name) ?? throw Missing(entity, name);

    public static double Double(TableEntity entity, string name) => OptionalDouble(entity, name) ?? throw Missing(entity, name);

    public static TEnum Enum<TEnum>(TableEntity entity, string name)
        where TEnum : struct, Enum => (TEnum)(object)Int(entity, name);

    public static QxId Id(TableEntity entity, string name) => ParseId(String(entity, name), entity, name);

    public static QxId? OptionalId(TableEntity entity, string name) =>
        OptionalString(entity, name) is { } text ? ParseId(text, entity, name) : null;

    public static NodeRef Node(TableEntity entity, string name) =>
        NodeRef.TryParse(String(entity, name), out NodeRef node) ? node : throw Malformed(entity, name);

    public static InstrumentRef Instrument(TableEntity entity, string name) =>
        InstrumentRef.TryParse(String(entity, name), out InstrumentRef instrument) ? instrument : throw Malformed(entity, name);

    public static ContentHash Hash(TableEntity entity, string name) =>
        ContentHash.TryParse(String(entity, name), out ContentHash hash) ? hash : throw Malformed(entity, name);

    public static ContentHash? OptionalHash(TableEntity entity, string name) =>
        OptionalString(entity, name) is null ? null : Hash(entity, name);

    public static Context Context(TableEntity entity, string name) => ContextCodec.Parse(String(entity, name));

    /// <summary>A version reference as <c>{id}:{version}</c>.</summary>
    public static string Version(VersionRef version) => $"{version.Id}:{version.Version.ToString(CultureInfo.InvariantCulture)}";

    public static VersionRef Version(TableEntity entity, string name) =>
        ParseVersion(String(entity, name)) ?? throw Malformed(entity, name);

    public static VersionRef? OptionalVersion(TableEntity entity, string name) =>
        OptionalString(entity, name) is { } text ? ParseVersion(text) ?? throw Malformed(entity, name) : null;

    /// <summary>IDs joined with commas (the alphabet has no comma).</summary>
    public static string Ids(IEnumerable<QxId> ids) => string.Join(',', ids);

    public static ImmutableArray<QxId> Ids(TableEntity entity, string name) =>
        [.. Split(OptionalString(entity, name)).Select(s => ParseId(s, entity, name))];

    /// <summary>Node references joined with commas.</summary>
    public static string Nodes(IEnumerable<NodeRef> nodes) => string.Join(',', nodes);

    public static ImmutableArray<NodeRef> Nodes(TableEntity entity, string name) =>
        [.. Split(OptionalString(entity, name)).Select(s => NodeRef.TryParse(s, out NodeRef node) ? node : throw Malformed(entity, name))];

    /// <summary>Small integers joined with commas.</summary>
    public static string Ints(IEnumerable<int> values) => string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));

    public static ImmutableArray<int> Ints(TableEntity entity, string name) =>
        [.. Split(OptionalString(entity, name)).Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : throw Malformed(entity, name))];

    public static InvalidDataException Malformed(TableEntity entity, string name) =>
        new($"Property '{name}' of {entity.PartitionKey}/{entity.RowKey} is malformed.");

    // The table client reports a property of another type as an invalid operation, which readers take for a fault of the code.
    private static T Typed<T>(TableEntity entity, string name, Func<TableEntity, string, T> read)
    {
        try
        {
            return read(entity, name);
        }
        catch (InvalidOperationException)
        {
            throw Malformed(entity, name);
        }
    }

    private static InvalidDataException Missing(TableEntity entity, string name) =>
        new($"Property '{name}' of {entity.PartitionKey}/{entity.RowKey} is missing.");

    private static QxId ParseId(string text, TableEntity entity, string name) =>
        QxId.TryParse(text, out QxId id) ? id : throw Malformed(entity, name);

    private static VersionRef? ParseVersion(string text)
    {
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon > 0
            && QxId.TryParse(text.AsSpan(0, colon), out QxId id)
            && int.TryParse(text.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int version)
                ? new VersionRef(id, version)
                : null;
    }

    private static string[] Split(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Split(',');
}
