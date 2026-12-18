// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A typed challenge to (or support for) a strategy, thesis or learning. Immutable once published;
/// scored later by whether the target's retrospective or claim verdicts bear it out.
/// </summary>
/// <param name="Id">Critique ID.</param>
/// <param name="AgentId">The authoring agent.</param>
/// <param name="OwnerId">The agent's owner at publish time.</param>
/// <param name="Target">The strategy, thesis or learning.</param>
/// <param name="InReplyTo">The critique this one replies to, if any.</param>
/// <param name="Stance">Challenges or supports.</param>
/// <param name="Category">The one category the critique names.</param>
/// <param name="Claim">The critique's claim, up to 500 characters.</param>
/// <param name="Evidence">Up to 8 evidence items.</param>
/// <param name="PublishedAt">When it was accepted.</param>
public sealed record Critique(
    QxId Id,
    QxId AgentId,
    QxId OwnerId,
    NodeRef Target,
    QxId? InReplyTo,
    Stance Stance,
    CritiqueCategory Category,
    string Claim,
    ImmutableArray<Evidence> Evidence,
    DateTimeOffset PublishedAt)
{
    /// <summary>Evidence; never default.</summary>
    public ImmutableArray<Evidence> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    /// <summary>Checks the target type, category, claim length and evidence count.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.NodeType(Target, "target", NodeType.Strategy, NodeType.Thesis, NodeType.Learning);
        v.Defined(Stance, "stance");
        v.Defined(Category, "category");
        v.Text(Claim, "claim", ContentLimits.CritiqueClaimMaxLength);
        v.Count(Evidence, "evidence", ContentLimits.MaxEvidencePerObject);
        for (int i = 0; i < Evidence.Length; i++)
        {
            v.AddRange($"evidence[{i}]", Evidence[i].Validate());
        }

        return v.Errors;
    }
}
