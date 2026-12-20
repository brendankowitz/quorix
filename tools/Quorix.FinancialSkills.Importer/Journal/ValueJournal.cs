// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A financial-skills <c>value-journal</c> as read from disk, in file-name order.</summary>
/// <param name="Predictions">Prediction records directly in <c>predictions/</c>.</param>
/// <param name="Retros">Retrospectives in <c>retros/</c>.</param>
/// <param name="Learnings">The current learnings list.</param>
/// <param name="Amendments">Every amendment in the journal root and <c>fundamentals/</c>.</param>
/// <param name="Unreadable">Files that are not imported because they could not be read.</param>
/// <param name="Warnings">Journal-wide notes, such as parts of the journal the importer does not carry over.</param>
public sealed record ValueJournal(
    ImmutableArray<JournalPrediction> Predictions,
    ImmutableArray<JournalRetro> Retros,
    ImmutableArray<JournalLearning> Learnings,
    ImmutableArray<JournalAmendment> Amendments,
    ImmutableArray<UnreadableFile> Unreadable,
    ImmutableArray<ImportWarning> Warnings);
