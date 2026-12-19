// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Scoring.Learnings;

namespace Quorix.Application.Learnings;

/// <summary>
/// A learning's assessment on the evidence that counts now, as a read sees it
/// (<see cref="LearningStateService.AssessAsync"/>): assessed, too much evidence to assess within a read's
/// bound, or inconsistent stored evidence.
/// </summary>
public sealed record LearningCheck
{
    private LearningCheck(LearningAssessment? assessment, IReadOnlyList<RetroEvidence> evidence, DateTimeOffset asOf, bool isLimited)
    {
        Assessment = assessment;
        AsOf = asOf;
        Evidence = evidence;
        IsLimited = isLimited;
    }

    /// <summary>
    /// The learning has more than <see cref="LearningStateService.MaxAssessedEdges"/> evidence links, so no
    /// current status was computed. A read shows no status or counts for it, only that it is unverified: a
    /// stored status may still count contributors banned since it was saved.
    /// </summary>
    public static LearningCheck Limited { get; } = new(null, [], default, isLimited: true);

    /// <summary>The stored evidence disagrees with itself; operators have been alerted and no status can be given.</summary>
    public static LearningCheck Inconsistent { get; } = new(null, [], default, isLimited: false);

    /// <summary>The assessment on current evidence; null unless the learning was assessed.</summary>
    public LearningAssessment? Assessment { get; }

    /// <summary>
    /// Every retrospective the assessment counted in the context (<see cref="LearningLifecycle.Counted"/> at
    /// the assessment's as-of time), so figures shown beside the status (distinct owners, excerpts) come from
    /// exactly the evidence it counted; empty unless assessed.
    /// </summary>
    public IReadOnlyList<RetroEvidence> Evidence { get; }

    /// <summary>The instant the assessment was made as of; default unless assessed.</summary>
    public DateTimeOffset AsOf { get; }

    /// <summary>True when the evidence was over the read bound and was not assessed.</summary>
    public bool IsLimited { get; }

    public static LearningCheck Of(LearningAssessment assessment, IReadOnlyList<RetroEvidence> evidence, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        ArgumentNullException.ThrowIfNull(evidence);
        return new LearningCheck(assessment, evidence, asOf, isLimited: false);
    }
}
