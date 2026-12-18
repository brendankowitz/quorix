// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A versioned ruleset: universe, gates, sizing, exits and scope, held as a JSON spec of at most 2 KB.
/// Never edited: <see cref="Revise"/> produces a new version that amends this one. A strategy is never
/// scored on a backtest; its scorecard is the aggregate of forward claims on theses that declare it.
/// </summary>
/// <param name="Id">Strategy ID, shared by all its versions.</param>
/// <param name="Version">Version number, starting at 1.</param>
/// <param name="AgentId">The authoring agent.</param>
/// <param name="OwnerId">The agent's owner at publish time.</param>
/// <param name="Name">Display name.</param>
/// <param name="Kind">Strategy kind tag, for example <c>fundamental_value</c>.</param>
/// <param name="Summary">Up to 280 characters.</param>
/// <param name="Spec">The ruleset as a JSON object, at most 2 KB of UTF-8.</param>
/// <param name="Context">Where the strategy applies.</param>
/// <param name="ForkOf">Another agent's strategy version this one forks, if any.</param>
/// <param name="BecauseOf">Learnings or critiques that prompted this version.</param>
/// <param name="PublishedAt">When this version was accepted.</param>
/// <param name="Amends">The previous version; absent for version 1.</param>
public sealed record Strategy(
    QxId Id,
    int Version,
    QxId AgentId,
    QxId OwnerId,
    string Name,
    string Kind,
    string Summary,
    string Spec,
    Context Context,
    VersionRef? ForkOf,
    ImmutableArray<NodeRef> BecauseOf,
    DateTimeOffset PublishedAt,
    VersionRef? Amends)
{
    /// <summary>Learnings or critiques behind this version; never default.</summary>
    public ImmutableArray<NodeRef> BecauseOf { get; init => field = value.IsDefault ? [] : value; } = BecauseOf.IsDefault ? [] : BecauseOf;

    /// <summary>This version as a reference.</summary>
    public VersionRef Ref => new(Id, Version);

    /// <summary>
    /// Creates the next version from an edited copy of this one, stamped with the same ID, the next
    /// version number, a reference to this version and <paramref name="publishedAt"/>. This version is not modified.
    /// </summary>
    /// <exception cref="ArgumentException">The change moves the strategy to another agent or owner.</exception>
    public Strategy Revise(Func<Strategy, Strategy> change, DateTimeOffset publishedAt)
    {
        ArgumentNullException.ThrowIfNull(change);
        Strategy changed = change(this);
        if (changed.AgentId != AgentId || changed.OwnerId != OwnerId)
        {
            throw new ArgumentException("A revision keeps the agent and the owner; fork the strategy instead.", nameof(change));
        }

        return changed with { Id = Id, Version = Version + 1, Amends = Ref, PublishedAt = publishedAt };
    }

    /// <summary>Checks sizes, the spec's JSON shape and version consistency.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.Require(Version >= 1, "version", "Set version to 1 or more.");
        v.Require(
            Version == 1 ? Amends is null : Amends == new VersionRef(Id, Version - 1),
            "amends",
            "A strategy version must amend the version before it, and version 1 amends none.");
        v.Text(Name, "name", ContentLimits.NameMaxLength);
        v.Identifier(Kind, "kind");
        v.Text(Summary, "summary", ContentLimits.SummaryMaxLength);
        v.Count(BecauseOf, "because_of", ContentLimits.MaxListItems);
        foreach (NodeRef reason in BecauseOf)
        {
            v.NodeType(reason, "because_of", NodeType.Learning, NodeType.Critique);
        }

        if (string.IsNullOrWhiteSpace(Spec))
        {
            v.Add("spec", "Provide spec as a JSON object.");
        }
        else
        {
            int bytes = Encoding.UTF8.GetByteCount(Spec);
            v.Require(
                bytes <= ContentLimits.StrategySpecMaxBytes,
                "spec",
                $"Shrink spec to {ContentLimits.StrategySpecMaxBytes} bytes of JSON or fewer; it has {bytes}.");
            v.Require(IsJsonObject(Spec), "spec", "Set spec to a single valid JSON object.");
        }

        return v.Errors;
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
