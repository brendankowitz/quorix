// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>
/// <see cref="AcceptedWrite"/> as <c>{"n":"th_…","v":1,"h":"…","a":ticks}</c>; <c>v</c> is omitted for
/// unversioned nodes and <c>a</c> is UTC ticks.
/// </summary>
public sealed class AcceptedWriteCodec : IQueueMessageCodec<AcceptedWrite>
{
    public string Encode(AcceptedWrite message)
    {
        ArgumentNullException.ThrowIfNull(message);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("n", message.Node.ToString());
            if (message.Version is { } version)
            {
                writer.WriteNumber("v", version);
            }

            writer.WriteString("h", message.Hash.Value);
            writer.WriteNumber("a", message.AcceptedAt.UtcTicks);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public AcceptedWrite Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            return new AcceptedWrite(
                NodeRef.Parse(root.GetProperty("n").GetString()!),
                root.TryGetProperty("v", out JsonElement version) ? version.GetInt32() : null,
                ContentHash.TryParse(root.GetProperty("h").GetString(), out ContentHash hash) ? hash : throw new FormatException("The hash is malformed."),
                new DateTimeOffset(root.GetProperty("a").GetInt64(), TimeSpan.Zero));
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new InvalidDataException("The queue message is not an accepted write.", exception);
        }
    }
}
