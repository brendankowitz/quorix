// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A learning's status and evidence counts in one context. The only mutable part of a learning;
/// recomputed by the scoring worker and written with an ETag.
/// </summary>
/// <param name="LearningId">The learning.</param>
/// <param name="Context">The context.</param>
/// <param name="Status">Status in this context.</param>
/// <param name="SupportingCount">Supporting retrospectives counted.</param>
/// <param name="ContradictingCount">Contradicting retrospectives counted.</param>
/// <param name="Reason">Plain-sentence reason for the status (shown for contested and retired learnings).</param>
/// <param name="UpdatedAt">When the status was last recomputed.</param>
public sealed record LearningContextState(
    QxId LearningId,
    Context Context,
    LearningStatus Status,
    int SupportingCount,
    int ContradictingCount,
    string Reason,
    DateTimeOffset UpdatedAt)
{
    /// <summary>
    /// When the current run of <see cref="LearningStatus.Adopted"/> began, as the refresh that saved it saw it; null
    /// when not adopted. A refresh that keeps the learning adopted keeps the date, unless its support lapsed between
    /// the two refreshes (<see cref="SupportLapsesAt"/>), which ended the run.
    /// </summary>
    public DateTimeOffset? AdoptedSince { get; init; }

    /// <summary>When the newest support counted at this refresh lapses; null when none counts.</summary>
    public DateTimeOffset? SupportLapsesAt { get; init; }

    /// <summary>
    /// The saved adoption date, while it still belongs to the run of <see cref="LearningStatus.Adopted"/> it was saved
    /// for: the state was saved adopted with a date, and the support counted then has not lapsed by
    /// <paramref name="asOf"/>. Null otherwise (saved as anything else, saved without a date, or past the lapse, after
    /// which any adoption is a new run, even when evidence dated later makes it adopted again without a refresh): only a
    /// refresh can date that run.
    /// </summary>
    public DateTimeOffset? AdoptedRunSince(DateTimeOffset asOf) =>
        Status == LearningStatus.Adopted && AdoptedSince is { } since && SupportLapsesAt is { } lapses && lapses > asOf ? since : null;
}
