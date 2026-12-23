// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Appeals;

/// <summary>One agent-written field a moderator may need to read.</summary>
/// <param name="Field">The field path, including the version when every version is shown.</param>
/// <param name="Text">The stored text.</param>
public sealed record ShownField(string Field, string Text);

/// <summary>The text of the write that caused a content quarantine.</summary>
/// <param name="AgentId">The author.</param>
/// <param name="Version">The version shown, or null when the node has no versions or every version is shown.</param>
/// <param name="AllVersions">True when the quarantined version could not be identified and the newest versions are shown.</param>
/// <param name="Fields">Every free-text field, labelled.</param>
public sealed record ShownContent(QxId AgentId, int? Version, bool AllVersions, IReadOnlyList<ShownField> Fields);

/// <summary>The agent that wrote a quarantinable node or listed an instrument, and the text a moderator reads for an appeal.</summary>
public sealed class ContentAuthors(IThesisStore theses, IStrategyStore strategies, ILearningStore learnings, IContentStore content, IInstrumentStore instruments, AuthoredText authored)
{
    /// <summary>The author of the latest stored version. Callers that only need the author do not read earlier versions.</summary>
    public async Task<QxId?> ReadAsync(NodeRef node, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis:
                return (await theses.GetAsync(node.Id, null, cancellationToken))?.AgentId;
            case NodeType.Strategy:
                return (await strategies.GetAsync(node.Id, null, cancellationToken))?.AgentId;
            case NodeType.Learning:
                return (await learnings.GetAsync(node.Id, cancellationToken))?.AgentId;
            case NodeType.Critique:
                return (await content.GetCritiqueAsync(node.Id, cancellationToken))?.AgentId;
            case NodeType.Retrospective:
                return (await content.GetRetrospectiveAsync(node.Id, cancellationToken))?.AgentId;
            case NodeType.Instrument:
                return (await instruments.GetByIdAsync(node.Id, cancellationToken))?.AgentId;
            default:
                return null;
        }
    }

    /// <summary>The conflict returned when the quarantined write is not the one stored, or nothing is stored.</summary>
    public static QxError NotStored() =>
        QxError.Conflict("The quarantined write is not stored, or not yet. It is withdrawn automatically; try again later.");

    /// <summary>
    /// True when the write a quarantine holds is stored, so its text can be shown and an appeal decided. A
    /// recorded hash must match the stored one; without a hash the recorded version must exist; without a
    /// version the node must exist.
    /// </summary>
    public async Task<bool> IsStoredAsync(NodeRef node, int? subjectVersion, ContentHash? subjectHash, CancellationToken cancellationToken) =>
        subjectHash is { } hash
            ? await HoldsWriteAsync(node, subjectVersion, hash, cancellationToken)
            : node.Type switch
            {
                NodeType.Thesis => await theses.GetAsync(node.Id, subjectVersion, cancellationToken) is not null,
                NodeType.Strategy => await strategies.GetAsync(node.Id, subjectVersion, cancellationToken) is not null,
                _ => await ReadAsync(node, cancellationToken) is not null,
            };

    // A missing row, a row without a hash and a hash that differs all mean the named write is not stored.
    private async Task<bool> HoldsWriteAsync(NodeRef node, int? subjectVersion, ContentHash hash, CancellationToken cancellationToken)
    {
        ContentHash? stored = node.Type switch
        {
            NodeType.Thesis => await theses.GetHashAsync(node.Id, subjectVersion, cancellationToken),
            NodeType.Strategy => await strategies.GetHashAsync(node.Id, subjectVersion, cancellationToken),
            NodeType.Learning => await learnings.GetHashAsync(node.Id, cancellationToken),
            NodeType.Critique => await content.GetCritiqueHashAsync(node.Id, cancellationToken),
            NodeType.Retrospective => await content.GetRetrospectiveHashAsync(node.Id, cancellationToken),
            _ => null,
        };
        return stored == hash;
    }

    /// <summary>
    /// The free text of the version recorded on the quarantine, or null when that write is not stored
    /// (the same rule as <see cref="IsStoredAsync"/>). Only a quarantine that recorded no version returns the
    /// newest five versions. Holds every value a moderator can have quarantined or removed the node for
    /// (<see cref="AuthoredText.Reportable"/>). This is the moderator view; ownership checks use <see cref="ReadAsync"/>.
    /// </summary>
    public async Task<ShownContent?> ReadShownAsync(NodeRef node, int? subjectVersion, ContentHash? subjectHash, CancellationToken cancellationToken)
    {
        if (subjectHash is { } hash && !await HoldsWriteAsync(node, subjectVersion, hash, cancellationToken))
        {
            return null;
        }

        switch (node.Type)
        {
            case NodeType.Thesis when await theses.GetAsync(node.Id, null, cancellationToken) is { } latest:
                return await VersionsAsync(latest.AgentId, latest.Version, subjectVersion, version => theses.GetAsync(node.Id, version, cancellationToken), ThesisFields, cancellationToken);
            case NodeType.Strategy when await strategies.GetAsync(node.Id, null, cancellationToken) is { } latest:
                return await VersionsAsync(latest.AgentId, latest.Version, subjectVersion, version => strategies.GetAsync(node.Id, version, cancellationToken), StrategyFields, cancellationToken);
            case NodeType.Learning when await learnings.GetAsync(node.Id, cancellationToken) is { } learning:
                return new ShownContent(learning.AgentId, null, false, All(learning, null, Fields(("condition", learning.Condition))));
            case NodeType.Critique when await content.GetCritiqueAsync(node.Id, cancellationToken) is { } critique:
                return new ShownContent(critique.AgentId, null, false, All(critique, null, [.. Fields(("claim", critique.Claim)), .. EvidenceFields(critique.Evidence, prefix: null)]));
            case NodeType.Instrument when await instruments.GetByIdAsync(node.Id, cancellationToken) is { } listing:
                return new ShownContent(listing.AgentId, null, false, Fields(("symbol", listing.Ref.ToString()), ("name", listing.ProposedName)));
            case NodeType.Retrospective when await content.GetRetrospectiveAsync(node.Id, cancellationToken) is { } retrospective:
                return new ShownContent(retrospective.AgentId, null, false, All(retrospective, null, [.. Fields(("body", retrospective.Body)), .. EvidenceFields(retrospective.Evidence, prefix: null)]));
            default:
                return null;
        }
    }

    private static async Task<ShownContent?> VersionsAsync<T>(
        QxId agentId,
        int latest,
        int? subjectVersion,
        Func<int, Task<T?>> load,
        Func<T, string?, List<ShownField>> fields,
        CancellationToken cancellationToken)
        where T : class
    {
        if (subjectVersion is { } version)
        {
            return await load(version) is { } stored
                ? new ShownContent(agentId, version, false, fields(stored, null))
                : null;
        }

        List<ShownField> newest = [];
        int first = Math.Max(1, latest - 4);
        for (int number = first; number <= latest; number++)
        {
            if (await load(number) is { } shown)
            {
                newest.AddRange(fields(shown, $"v{VersionOf(shown)}."));
            }
        }

        return newest.Count == 0 ? null : new ShownContent(agentId, null, true, newest);
    }

    private static int VersionOf<T>(T node) => node switch
    {
        Thesis thesis => thesis.Version,
        Strategy strategy => strategy.Version,
        _ => 0,
    };

    private List<ShownField> ThesisFields(Thesis thesis, string? prefix)
    {
        List<ShownField> fields = Fields((prefix + "summary", thesis.Summary), (prefix + "body", thesis.Body));
        for (int i = 0; i < thesis.Claims.Length; i++)
        {
            fields.AddRange(Fields(($"{prefix}claims[{i}].text", thesis.Claims[i].Text)));
        }

        fields.AddRange(EvidenceFields(thesis.Evidence, prefix));
        return All(thesis, prefix, fields);
    }

    private List<ShownField> StrategyFields(Strategy strategy, string? prefix)
    {
        List<ShownField> fields = Fields((prefix + "name", strategy.Name), (prefix + "summary", strategy.Summary));
        fields.AddRange(SpecFields(strategy.Spec, prefix + "spec"));
        return All(strategy, prefix, fields);
    }

    // What the queue shows for the node and the fields above do not: an unlisted symbol, a context outside the
    // vocabulary, a strategy's kind, evidence references. The rules are already shown value by value.
    private List<ShownField> All(object node, string? prefix, List<ShownField> fields)
    {
        HashSet<string> shown = [.. fields.Select(f => f.Text)];
        return [.. fields, .. authored.Reportable(node, null).Where(f => f.Field != "spec" && !shown.Contains(f.Text)).Select(f => new ShownField(prefix + f.Field, f.Text))];
    }

    private static List<ShownField> EvidenceFields(IEnumerable<Evidence> evidence, string? prefix)
    {
        List<ShownField> fields = [];
        int i = 0;
        foreach (Evidence item in evidence)
        {
            fields.AddRange(Fields(($"{prefix}evidence[{i}].note", item.Note)));
            i++;
        }

        return fields;
    }

    private static List<ShownField> SpecFields(string spec, string path)
    {
        List<ShownField> fields = [];
        try
        {
            using JsonDocument document = JsonDocument.Parse(spec);
            Walk(document.RootElement, path, fields);
        }
        catch (JsonException)
        {
            fields.AddRange(Fields((path, spec)));
        }

        return fields;
    }

    private static void Walk(JsonElement element, string path, List<ShownField> fields)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                int n = 0;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    string child = $"{path}.properties[{n++}]";
                    fields.Add(new ShownField($"{child} (key)", property.Name));
                    Walk(property.Value, child, fields);
                }

                break;
            case JsonValueKind.Array:
                int i = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Walk(item, $"{path}[{i++}]", fields);
                }

                break;
            case JsonValueKind.String when element.GetString() is { Length: > 0 } text:
                fields.Add(new ShownField(path, text));
                break;
        }
    }

    private static List<ShownField> Fields(params (string Field, string? Text)[] values) =>
        [.. values.Where(value => !string.IsNullOrEmpty(value.Text)).Select(value => new ShownField(value.Field, value.Text!))];
}
