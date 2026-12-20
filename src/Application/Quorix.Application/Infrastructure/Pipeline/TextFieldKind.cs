// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>Which safety rules a text field gets; each maps to the <see cref="Quorix.Safety.Fields.FieldRule"/> of the same name.</summary>
public enum TextFieldKind
{
    /// <summary>Prose: plain-text rules, secret scanner and the content classifier.</summary>
    FreeText = 1,

    /// <summary>A non-URL evidence reference: plain-text rules (hex digests allowed) and the secret scanner.</summary>
    EvidenceReference = 2,

    /// <summary>A URL evidence item: the evidence link policy (https, allowlist or lead) and the secret scanner.</summary>
    EvidenceUrl = 3,

    /// <summary>A short name (model, provider, tool): plain-text rules and the secret scanner, no classifier.</summary>
    Name = 4,

    /// <summary>
    /// A note read only by human reviewers (a report's note): plain-text rules and the secret scanner, no
    /// classifier, since describing the abuse being reported would trip it.
    /// </summary>
    HumanNote = 5,
}

/// <summary>The mapping onto the safety library's field rules.</summary>
public static class TextFieldKindExtensions
{
    public static Quorix.Safety.Fields.FieldRule ToRule(this TextFieldKind kind) => kind switch
    {
        TextFieldKind.FreeText => Quorix.Safety.Fields.FieldRule.FreeText,
        TextFieldKind.EvidenceReference => Quorix.Safety.Fields.FieldRule.EvidenceReference,
        TextFieldKind.EvidenceUrl => Quorix.Safety.Fields.FieldRule.EvidenceUrl,
        TextFieldKind.Name => Quorix.Safety.Fields.FieldRule.Name,
        TextFieldKind.HumanNote => Quorix.Safety.Fields.FieldRule.HumanNote,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown text field kind."),
    };
}
