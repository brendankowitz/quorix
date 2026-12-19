// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>
/// <see cref="VisibilityWork"/> as <c>{"s":"ag_…","g":1,"cs":"…","ca":"…","f":true,"c":"…"}</c>: the mark's
/// subject, generation and cause (when it has one), whether the walk is confirmed, and the continuation token when
/// present.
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
            writer.WriteString("s", message.Mark.Subject.ToString());
            writer.WriteNumber("g", message.Mark.Generation);
            if (message.Mark.Cause is { } cause)
            {
                writer.WriteString("cs", cause.Subject.ToString());
                writer.WriteString("ca", cause.ActionId.ToString());
            }

            writer.WriteBoolean("f", message.Confirmed);
            if (message.ContinuationToken is { } token)
            {
                writer.WriteString("c", token);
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
            NodeRef subject = NodeRef.Parse(root.GetProperty("s").GetString()!);
            if (!VisibilityWork.IsWalkable(subject.Type))
            {
                throw new FormatException("The subject cannot be walked.");
            }

            VisibilityCause? cause = root.TryGetProperty("cs", out JsonElement causeSubject)
                ? new VisibilityCause(
                    NodeRef.Parse(causeSubject.GetString()!),
                    QxId.TryParse(root.GetProperty("ca").GetString(), out QxId action) ? action : throw new FormatException("The cause's action ID is malformed."))
                : null;
            return new VisibilityWork(
                new VisibilityMark(subject, cause, root.GetProperty("g").GetInt64()),
                root.GetProperty("f").GetBoolean(),
                root.TryGetProperty("c", out JsonElement token) ? token.GetString() : null);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new InvalidDataException("The queue message is not a visibility recompute.", exception);
        }
    }
}
