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
    private LearningCheck(LearningAssessment? assessment, bool isLimited)
    {
        Assessment = assessment;
        IsLimited = isLimited;
    }

    /// <summary>
    /// The learning has more than <see cref="LearningStateService.MaxAssessedEdges"/> evidence links, so no
    /// current status was computed. A read may show the stored status, labelled as such.
    /// </summary>
    public static LearningCheck Limited { get; } = new(null, isLimited: true);

    /// <summary>The stored evidence disagrees with itself; operators have been alerted and no status can be given.</summary>
    public static LearningCheck Inconsistent { get; } = new(null, isLimited: false);

    /// <summary>The assessment on current evidence; null unless the learning was assessed.</summary>
    public LearningAssessment? Assessment { get; }

    /// <summary>True when the evidence was over the read bound and was not assessed.</summary>
    public bool IsLimited { get; }

    public static LearningCheck Of(LearningAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        return new LearningCheck(assessment, isLimited: false);
    }
}
