// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A retrospective (<c>retros/&lt;date&gt;-&lt;T or portfolio&gt;.md</c>) parsed from the retro-report template.</summary>
/// <param name="File">Path relative to the journal root.</param>
/// <param name="Stem">The file name without extension, which <c>learnings.md</c> cites as the retro id.</param>
/// <param name="Date">The date in the file name.</param>
/// <param name="Subject">The ticker or <c>portfolio</c> in the file name.</param>
/// <param name="PredictionIds">The prediction ids on the <c>Predictions reviewed:</c> line.</param>
/// <param name="DecisionQuality">Null when the line is missing or still the template placeholder.</param>
/// <param name="OutcomeQuality">Null when the line is missing or still the template placeholder.</param>
/// <param name="BiasChecks">The biases whose line in <c>Bias check</c> has an answer.</param>
/// <param name="Attribution">Factors stated with a percentage, as basis points.</param>
/// <param name="ReviewedClaims">The claims the Claims table reviews, by journal claim id.</param>
/// <param name="Sections">Each <c>##</c> section's heading and text, in document order.</param>
/// <param name="Warnings">Parts of the file that were read but cannot be carried over.</param>
public sealed record JournalRetro(
    string File,
    string Stem,
    DateOnly Date,
    string Subject,
    ImmutableArray<string> PredictionIds,
    Quality? DecisionQuality,
    Quality? OutcomeQuality,
    ImmutableArray<BiasCheck> BiasChecks,
    ImmutableArray<KeyValuePair<string, int>> Attribution,
    ImmutableArray<ReviewedClaim> ReviewedClaims,
    ImmutableArray<RetroSection> Sections,
    ImmutableArray<ImportWarning> Warnings);
