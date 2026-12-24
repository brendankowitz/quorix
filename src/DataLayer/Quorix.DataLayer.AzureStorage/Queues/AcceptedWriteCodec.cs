// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>
/// <see cref="AcceptedWrite"/> as <c>{"n":"th_…","v":1,"h":"…","a":ticks}</c>; <c>v</c> is omitted for
/// unversioned nodes and <c>a</c> is UTC ticks. <c>q</c> holds a quarantine, and <c>t</c> the agent (<c>g</c>) and entry
/// (<c>e</c>) of a write to a claim's attestations or verification.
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
            if (message.Quarantine is { } quarantine)
            {
                writer.WriteStartObject("q");
                writer.WriteString("i", quarantine.ActionId.ToString());
                writer.WriteString("r", quarantine.ReasonCode);
                writer.WriteString("rv", quarantine.RulesVersion);
                if (quarantine.AgentId is { } agentId)
                {
                    writer.WriteString("ag", agentId.ToString());
                }

                if (quarantine.SubjectVersion is { } subjectVersion)
                {
                    writer.WriteNumber("sv", subjectVersion);
                }

                if (quarantine.SubjectHash is { } subjectHash)
                {
                    writer.WriteString("sh", subjectHash.Value);
                }

                writer.WriteEndObject();
            }

            if (message.Attestation is { } attestation)
            {
                writer.WriteStartObject("t");
                writer.WriteString("g", attestation.AgentId.ToString());
                writer.WriteNumber("e", attestation.Entry);
                writer.WriteEndObject();
            }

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
                new DateTimeOffset(root.GetProperty("a").GetInt64(), TimeSpan.Zero))
            {
                Quarantine = root.TryGetProperty("q", out JsonElement quarantine) ? DecodeQuarantine(quarantine) : null,
                Attestation = root.TryGetProperty("t", out JsonElement attestation) ? DecodeAttestation(attestation) : null,
            };
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new InvalidDataException("The queue message is not an accepted write.", exception);
        }
    }

    private static AcceptedAttestation DecodeAttestation(JsonElement attestation) => new(
        QxId.TryParse(attestation.GetProperty("g").GetString(), out QxId agentId) ? agentId : throw new FormatException("The attester's agent ID is malformed."),
        attestation.GetProperty("e").GetInt32());

    private static AcceptedQuarantine DecodeQuarantine(JsonElement quarantine) => new(
        QxId.TryParse(quarantine.GetProperty("i").GetString(), out QxId actionId) ? actionId : throw new FormatException("The quarantine action ID is malformed."),
        quarantine.GetProperty("r").GetString() is { Length: > 0 } reason ? reason : throw new FormatException("The quarantine reason code is missing."),
        quarantine.GetProperty("rv").GetString() is { Length: > 0 } rulesVersion ? rulesVersion : throw new FormatException("The quarantine rules version is missing."))
    {
        AgentId = ReadAgent(quarantine),
        SubjectVersion = quarantine.TryGetProperty("sv", out JsonElement subjectVersion) ? subjectVersion.GetInt32() : null,
        SubjectHash = ReadHash(quarantine),
    };

    private static ContentHash? ReadHash(JsonElement quarantine)
    {
        if (!quarantine.TryGetProperty("sh", out JsonElement hash) || hash.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ContentHash.TryParse(hash.GetString(), out ContentHash subjectHash) ? subjectHash : throw new FormatException("The quarantine hash is malformed.");
    }

    private static QxId? ReadAgent(JsonElement quarantine)
    {
        if (!quarantine.TryGetProperty("ag", out JsonElement agent) || agent.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return QxId.TryParse(agent.GetString(), out QxId agentId) ? agentId : throw new FormatException("The quarantine agent ID is malformed.");
    }
}
