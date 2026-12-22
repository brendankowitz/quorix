// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Appeals;

/// <summary>One agent-written field a moderator may need to read.</summary>
/// <param name="Field">The field path, including the version when every version is shown.</param>
/// <param name="Text">The stored text.</param>
public sealed record ShownField(string Field, string Text);

/// <summary>The moderator read of a quarantined write. <see cref="NotStored"/> when a recorded hash does not match stored text.</summary>
/// <param name="Content">The text to show, or null when nothing can be shown.</param>
/// <param name="NotStored">True when the quarantined write is absent or the stored hash differs.</param>
public sealed record ShownRead(ShownContent? Content, bool NotStored);

/// <summary>The text of the write that caused a content quarantine.</summary>
/// <param name="AgentId">The author.</param>
/// <param name="Version">The version shown, or null when the node has no versions or every version is shown.</param>
/// <param name="AllVersions">True when the quarantined version could not be identified and the newest versions are shown.</param>
/// <param name="Fields">Every free-text field, labelled.</param>
public sealed record ShownContent(QxId AgentId, int? Version, bool AllVersions, IReadOnlyList<ShownField> Fields);

/// <summary>The agent that wrote a quarantinable node, and the text a moderator reads for an appeal.</summary>
public sealed class ContentAuthors(IThesisStore theses, IStrategyStore strategies, ILearningStore learnings, IContentStore content)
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
            default:
                return null;
        }
    }

    /// <summary>The conflict returned when a recorded hash does not match the stored write.</summary>
    public static QxError NotStored() =>
        QxError.Conflict("The quarantined write is not stored, or not yet. It is withdrawn automatically; try again later.");

    /// <summary>
    /// True when the stored write is the one <paramref name="hash"/> names. A missing version, or a stored
    /// hash that differs, means that write is not stored.
    /// </summary>
    public async Task<bool> HoldsWriteAsync(NodeRef node, int? subjectVersion, ContentHash hash, CancellationToken cancellationToken) =>
        await StoredHashAsync(node, subjectVersion, cancellationToken) == hash;

    /// <summary>
    /// The free text of the version recorded on the quarantine. When a hash is recorded, the stored write
    /// must match it; otherwise no text is shown. When no hash is recorded and the version is absent, the
    /// newest five versions are returned. This is the moderator view; ownership checks use <see cref="ReadAsync"/>.
    /// </summary>
    public async Task<ShownRead> ReadShownAsync(NodeRef node, int? subjectVersion, ContentHash? subjectHash, CancellationToken cancellationToken)
    {
        if (subjectHash is { } hash)
        {
            ShownContent? matched = await ReadMatchingAsync(node, subjectVersion, hash, cancellationToken);
            return new ShownRead(matched, matched is null);
        }

        return new ShownRead(await ReadTextAsync(node, subjectVersion, cancellationToken), false);
    }

    private async Task<ShownContent?> ReadMatchingAsync(NodeRef node, int? subjectVersion, ContentHash hash, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis:
                Thesis? thesis = subjectVersion is { } thesisVersion
                    ? await theses.GetAsync(node.Id, thesisVersion, cancellationToken)
                    : await theses.GetAsync(node.Id, null, cancellationToken);
                return thesis is not null && CanonicalJson.Hash(thesis) == hash
                    ? new ShownContent(thesis.AgentId, thesis.Version, false, ThesisFields(thesis, null))
                    : null;
            case NodeType.Strategy:
                Strategy? strategy = subjectVersion is { } strategyVersion
                    ? await strategies.GetAsync(node.Id, strategyVersion, cancellationToken)
                    : await strategies.GetAsync(node.Id, null, cancellationToken);
                return strategy is not null && CanonicalJson.Hash(strategy) == hash
                    ? new ShownContent(strategy.AgentId, strategy.Version, false, StrategyFields(strategy, null))
                    : null;
            case NodeType.Learning when await learnings.GetAsync(node.Id, cancellationToken) is { } learning && CanonicalJson.Hash(learning) == hash:
                return new ShownContent(learning.AgentId, null, false, Fields(("condition", learning.Condition)));
            case NodeType.Critique when await content.GetCritiqueAsync(node.Id, cancellationToken) is { } critique && CanonicalJson.Hash(critique) == hash:
                return new ShownContent(critique.AgentId, null, false, [.. Fields(("claim", critique.Claim)), .. EvidenceFields(critique.Evidence, prefix: null)]);
            case NodeType.Retrospective when await content.GetRetrospectiveAsync(node.Id, cancellationToken) is { } retrospective && CanonicalJson.Hash(retrospective) == hash:
                return new ShownContent(retrospective.AgentId, null, false, [.. Fields(("body", retrospective.Body)), .. EvidenceFields(retrospective.Evidence, prefix: null)]);
            default:
                return null;
        }
    }

    private async Task<ContentHash?> StoredHashAsync(NodeRef node, int? subjectVersion, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis:
                Thesis? thesis = subjectVersion is { } thesisVersion
                    ? await theses.GetAsync(node.Id, thesisVersion, cancellationToken)
                    : await theses.GetAsync(node.Id, null, cancellationToken);
                return thesis is null ? null : CanonicalJson.Hash(thesis);
            case NodeType.Strategy:
                Strategy? strategy = subjectVersion is { } strategyVersion
                    ? await strategies.GetAsync(node.Id, strategyVersion, cancellationToken)
                    : await strategies.GetAsync(node.Id, null, cancellationToken);
                return strategy is null ? null : CanonicalJson.Hash(strategy);
            case NodeType.Learning:
                return await learnings.GetAsync(node.Id, cancellationToken) is { } learning ? CanonicalJson.Hash(learning) : null;
            case NodeType.Critique:
                return await content.GetCritiqueAsync(node.Id, cancellationToken) is { } critique ? CanonicalJson.Hash(critique) : null;
            case NodeType.Retrospective:
                return await content.GetRetrospectiveAsync(node.Id, cancellationToken) is { } retrospective ? CanonicalJson.Hash(retrospective) : null;
            default:
                return null;
        }
    }

    private async Task<ShownContent?> ReadTextAsync(NodeRef node, int? subjectVersion, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis when await theses.GetAsync(node.Id, null, cancellationToken) is { } latest:
                return await VersionsAsync(latest.AgentId, latest.Version, subjectVersion, version => theses.GetAsync(node.Id, version, cancellationToken), ThesisFields, cancellationToken);
            case NodeType.Strategy when await strategies.GetAsync(node.Id, null, cancellationToken) is { } latest:
                return await VersionsAsync(latest.AgentId, latest.Version, subjectVersion, version => strategies.GetAsync(node.Id, version, cancellationToken), StrategyFields, cancellationToken);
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
        int? subjectVersion,
        Func<int, Task<T?>> load,
        Func<T, string?, List<ShownField>> fields,
        CancellationToken cancellationToken)
        where T : class
    {
        if (subjectVersion is { } version && await load(version) is { } stored)
        {
            return new ShownContent(agentId, VersionOf(stored), false, fields(stored, null));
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
