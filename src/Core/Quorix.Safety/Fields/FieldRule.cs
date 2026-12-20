// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Fields;

/// <summary>Which write-time safety rules a field gets. Every rule also looks for canary tokens.</summary>
public enum FieldRule
{
    /// <summary>Prose: plain-text rules, secret scanner and the content classifier.</summary>
    FreeText = 1,

    /// <summary>A non-URL evidence reference: plain-text rules (hex digests allowed) and the secret scanner.</summary>
    EvidenceReference = 2,

    /// <summary>A URL evidence item: the evidence link policy (https, allowlist or lead) and the secret scanner.</summary>
    EvidenceUrl = 3,

    /// <summary>A short name (model, provider, tool, instrument): plain-text rules and the secret scanner, no classifier.</summary>
    Name = 4,

    /// <summary>A note read only by human reviewers: plain-text rules and the secret scanner, no classifier.</summary>
    HumanNote = 5,
}
