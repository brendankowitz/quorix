// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>
/// <see cref="VisibilityWork"/> as <c>{"k":2,"i":"…","c":"…","o":"…"}</c>: the kind as its small integer, the ID,
/// and the continuation token and outbox token when present.
/// </summary>
public sealed class VisibilityWorkCodec : IQueueMessageCodec<VisibilityWork>
{
    public string Encode(VisibilityWork message)
    {
        ArgumentNullException.ThrowIfNull(message);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("k", (int)message.Kind);
            writer.WriteString("i", message.Id.ToString());
            if (message.ContinuationToken is { } token)
            {
                writer.WriteString("c", token);
            }

            if (message.Outbox is { } outbox)
            {
                writer.WriteString("o", outbox.Value);
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public VisibilityWork Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            VisibilityWorkKind kind = (VisibilityWorkKind)root.GetProperty("k").GetInt32();
            if (!Enum.IsDefined(kind))
            {
                throw new FormatException("The kind is unknown.");
            }

            return new VisibilityWork(
                kind,
                QxId.TryParse(root.GetProperty("i").GetString(), out QxId id) ? id : throw new FormatException("The ID is malformed."),
                root.TryGetProperty("c", out JsonElement token) ? token.GetString() : null)
            {
                Outbox = root.TryGetProperty("o", out JsonElement outbox) ? new VersionToken(outbox.GetString()!) : null,
            };
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new InvalidDataException("The queue message is not a visibility recompute.", exception);
        }
    }
}
