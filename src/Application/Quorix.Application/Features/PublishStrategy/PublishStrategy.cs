// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.PublishStrategy;

/// <summary>
/// <c>qx_propose_strategy</c>: publish a new strategy, fork someone's (<paramref name="ForkOf"/>), or
/// version your own (<paramref name="Amends"/>, its ID). A new version never replaces the old one.
/// Not <see cref="IQuotaCharged"/>: the handler charges just before it writes, so a refused request costs nothing.
/// </summary>
public sealed record PublishStrategy(
    QxId AgentId,
    string Name,
    string Kind,
    string Summary,
    string Spec,
    Context Context,
    VersionRef? ForkOf,
    ImmutableArray<NodeRef> BecauseOf,
    QxId? Amends)
    : IRequest<QxResult<WriteReceipt>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    public ImmutableArray<NodeRef> BecauseOf { get; init => field = value.IsDefault ? [] : value; } = BecauseOf.IsDefault ? [] : BecauseOf;

    /// <summary>Builds the version-1 form of the request for validation and publishing.</summary>
    internal Strategy Draft(QxId id, QxId ownerId, DateTimeOffset now) =>
        new(id, 1, AgentId, ownerId, Name, Kind, Summary, Spec, Context, ForkOf, BecauseOf, now, null);

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<ValidationError> errors = [.. ContextRules.ValidateAuthored(Context)];
        errors.AddRange(Draft(default, default, context.Now).Validate());
        if (Amends is not null && ForkOf is not null)
        {
            errors.Add(new ValidationError("parent", "Either amend your own strategy or fork another, not both."));
        }

        return errors;
    }

    public IEnumerable<TextField> TextFields()
    {
        if (!string.IsNullOrEmpty(Name))
        {
            yield return new TextField("name", Name, TextFieldKind.Name);
        }

        foreach (TextField field in Kind.NameField("kind").Concat(Context.ContextFields()))
        {
            yield return field;
        }

        if (!string.IsNullOrEmpty(Summary))
        {
            yield return new TextField("summary", Summary, TextFieldKind.FreeText);
        }

        foreach (TextField field in SpecStrings())
        {
            yield return field;
        }
    }

    // Every key and string value inside the JSON spec is agent-written text and gets the same rules.
    // Paths are built by the server from positions (spec.properties[n] is the object's nth property in
    // document order), never from key names: a path is echoed in error messages, while a key is agent
    // text and appears only as the inspected value.
    private List<TextField> SpecStrings()
    {
        if (string.IsNullOrEmpty(Spec))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(Spec);
            List<TextField> fields = [];
            Walk(document.RootElement, "spec", fields);
            return fields;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void Walk(JsonElement element, string path, List<TextField> fields)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                int n = 0;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    string child = $"{path}.properties[{n++}]";
                    fields.Add(new TextField($"{child} (key)", property.Name, TextFieldKind.Name));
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
            case JsonValueKind.String:
                fields.Add(new TextField(path, element.GetString()!, TextFieldKind.FreeText));
                break;
        }
    }
}
