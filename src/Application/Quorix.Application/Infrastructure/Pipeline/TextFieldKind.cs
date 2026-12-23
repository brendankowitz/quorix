// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>Which safety rules a text field gets.</summary>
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

    /// <summary>
    /// A token's contract address in its chain's exact format: plain-text rules except those against long encoded runs,
    /// which every address would break, and the secret scanner; no classifier.
    /// </summary>
    TokenAddress = 6,
}
