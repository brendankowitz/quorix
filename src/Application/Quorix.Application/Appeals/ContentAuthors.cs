// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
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
/// <param name="AllVersions">True when the quarantined version could not be identified.</param>
/// <param name="Fields">Every free-text field, labelled.</param>
public sealed record ShownContent(QxId AgentId, int? Version, bool AllVersions, IReadOnlyList<ShownField> Fields);

/// <summary>The agent that wrote a quarantinable node, and the text of the write that was quarantined.</summary>
public sealed class ContentAuthors(IThesisStore theses, IStrategyStore strategies, ILearningStore learnings, IContentStore content)
{
    public async Task<(QxId AgentId, IReadOnlyList<string> Text)?> ReadAsync(NodeRef node, CancellationToken cancellationToken)
    {
        ShownContent? shown = await ReadShownAsync(node, startsAt: null, cancellationToken);
        return shown is null ? null : (shown.AgentId, [.. shown.Fields.Select(field => field.Text)]);
    }

    /// <summary>
    /// The free text of the version whose publish time is <paramref name="startsAt"/>. When that version
    /// cannot be identified, every version is returned. A null <paramref name="startsAt"/> reads the latest version.
    /// </summary>
    public async Task<ShownContent?> ReadShownAsync(NodeRef node, DateTimeOffset? startsAt, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis when await theses.GetAsync(node.Id, null, cancellationToken) is { } latest:
                return await VersionsAsync(latest.AgentId, latest.Version, startsAt, version => theses.GetAsync(node.Id, version, cancellationToken), ThesisFields, cancellationToken);
            case NodeType.Strategy when await strategies.GetAsync(node.Id, null, cancellationToken) is { } latest:
                return await VersionsAsync(latest.AgentId, latest.Version, startsAt, version => strategies.GetAsync(node.Id, version, cancellationToken), StrategyFields, cancellationToken);
            case NodeType.Learning when await learnings.GetAsync(node.Id, cancellationToken) is { } learning:
                return new ShownContent(learning.AgentId, null, false, Fields(("condition", learning.Condition)));
            case NodeType.Critique when await content.GetCritiqueAsync(node.Id, cancellationToken) is { } critique:
                return new ShownContent(critique.AgentId, null, false, [.. Fields(("claim", critique.Claim)), .. EvidenceFields(critique.Evidence, prefix: null)]);
            case NodeType.Retrospective when await content.GetRetrospectiveAsync(node.Id, cancellationToken) is { } retrospective:
                return new ShownContent(retrospective.AgentId, null, false, [.. Fields(("body", retrospective.Body)), .. EvidenceFields(retrospective.Evidence, prefix: null)]);
            default:
                return null;
        }
    }

    private static async Task<ShownContent?> VersionsAsync<T>(
        QxId agentId,
        int latest,
        DateTimeOffset? startsAt,
        Func<int, Task<T?>> load,
        Func<T, string?, List<ShownField>> fields,
        CancellationToken cancellationToken)
        where T : class
    {
        List<T> versions = [];
        for (int version = 1; version <= latest; version++)
        {
            if (await load(version) is { } stored)
            {
                versions.Add(stored);
            }
        }

        if (versions.Count == 0)
        {
            return null;
        }

        if (startsAt is null)
        {
            T current = versions[^1];
            return new ShownContent(agentId, VersionOf(current), false, fields(current, null));
        }

        List<T> matched = [.. versions.Where(version => PublishedAt(version) == startsAt)];
        if (matched.Count == 1)
        {
            return new ShownContent(agentId, VersionOf(matched[0]), false, fields(matched[0], null));
        }

        List<ShownField> all = [];
        foreach (T version in versions)
        {
            all.AddRange(fields(version, $"v{VersionOf(version)}."));
        }

        return new ShownContent(agentId, null, true, all);
    }

    private static int VersionOf<T>(T node) => node switch
    {
        Thesis thesis => thesis.Version,
        Strategy strategy => strategy.Version,
        _ => 0,
    };

    private static DateTimeOffset PublishedAt<T>(T node) => node switch
    {
        Thesis thesis => thesis.PublishedAt,
        Strategy strategy => strategy.PublishedAt,
        _ => default,
    };

    private static List<ShownField> ThesisFields(Thesis thesis, string? prefix)
    {
        List<ShownField> fields = Fields((prefix + "summary", thesis.Summary), (prefix + "body", thesis.Body));
        for (int i = 0; i < thesis.Claims.Length; i++)
        {
            fields.AddRange(Fields(($"{prefix}claims[{i}].text", thesis.Claims[i].Text)));
        }

        fields.AddRange(EvidenceFields(thesis.Evidence, prefix));
        return fields;
    }

    private static List<ShownField> StrategyFields(Strategy strategy, string? prefix)
    {
        List<ShownField> fields = Fields((prefix + "name", strategy.Name), (prefix + "summary", strategy.Summary));
        fields.AddRange(SpecFields(strategy.Spec, prefix + "spec"));
        return fields;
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
