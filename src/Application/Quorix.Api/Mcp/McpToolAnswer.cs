// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Quorix.Api.Idempotency;

namespace Quorix.Api.Mcp;

/// <summary>
/// A tool's answer as the REST mirror would have sent it: the HTTP status, the JSON body and the headers
/// that carry meaning (ETag, replay, Location). <see cref="ToResult"/> makes it a compact tool result.
/// </summary>
internal sealed record McpToolAnswer(int Status, byte[]? Body)
{
    public string? ETag { get; init; }

    public bool Replayed { get; init; }

    public string? Location { get; init; }

    public bool IsError => Status >= StatusCodes.Status400BadRequest;

    public static McpToolAnswer From(RenderedResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return new McpToolAnswer(response.StatusCode, response.Body.Length > 0 ? response.Body : null) { Location = response.Location };
    }

    /// <summary>
    /// A refusal is the REST problem document itself (<c>status</c>, <c>code</c>, <c>detail</c>, field
    /// <c>errors</c>, <c>retry_after</c>) with <c>isError</c> set, plus <c>"replayed": true</c> when it is a
    /// refusal recorded under the call's Idempotency-Key (REST says so in a header). Any other answer is
    /// <c>{"status", "etag"?, "replayed"?, "location"?, "data"?}</c>, where <c>data</c> is the REST body
    /// unchanged, agent-written text still inside its <c>untrusted_text</c> envelopes; a revalidation that
    /// matched is <c>{"status": 304, "etag", "not_modified": true}</c> with no data. The same JSON is the
    /// structured content and the one text block, for clients that read only text.
    /// </summary>
    public CallToolResult ToResult()
    {
        byte[] json = IsError && Body is not null ? (Replayed ? MarkedReplay(Body) : Body) : Envelope();
        string text = Encoding.UTF8.GetString(json);
        using JsonDocument document = JsonDocument.Parse(json);
        return new CallToolResult
        {
            IsError = IsError,
            StructuredContent = document.RootElement.Clone(),
            Content = [new TextContentBlock { Text = text }],
        };
    }

    private static byte[] MarkedReplay(byte[] problem)
    {
        JsonObject document = JsonNode.Parse(problem)?.AsObject() ?? throw new InvalidOperationException("A recorded problem is a JSON object.");
        document["replayed"] = true;
        return JsonSerializer.SerializeToUtf8Bytes(document);
    }

    private byte[] Envelope()
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("status", Status);
            if (ETag is not null)
            {
                writer.WriteString("etag", ETag);
            }

            if (Status == StatusCodes.Status304NotModified)
            {
                writer.WriteBoolean("not_modified", true);
            }

            if (Replayed)
            {
                writer.WriteBoolean("replayed", true);
            }

            if (Location is not null)
            {
                writer.WriteString("location", Location);
            }

            if (Body is not null)
            {
                writer.WritePropertyName("data");
                writer.WriteRawValue(Body, skipInputValidation: false);
            }

            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }
}
