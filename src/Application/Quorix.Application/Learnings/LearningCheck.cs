// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Learnings;

/// <summary>
/// A learning's assessment in one context as a read sees it (<see cref="LearningStateService.AssessAsync"/>): the status
/// evaluated at <paramref name="AsOf"/> from the maintained tally of its counted evidence, and that tally, so figures
/// shown beside the status (owners, counts) are the ones it was computed from. Both are null while the learning's tally
/// may be incomplete (<see cref="IsLimited"/>): the learning aggregates have not been rebuilt over it since they were
/// introduced or dropped, so no status is computed from part of its evidence.
/// </summary>
public sealed record LearningCheck(LearningAssessment? Assessment, LearningEvidenceTally? Tally, DateTimeOffset AsOf)
{
    /// <summary>True when no status was computed: the read shows the learning as unverified, without counts.</summary>
    public bool IsLimited => Assessment is null;

    /// <summary>
    /// True while an aggregates reset is in progress: the learning's evidence may be deleted at any moment, so the read
    /// shows nothing of it, excerpts included.
    /// </summary>
    public bool EvidenceUnavailable { get; init; }

    /// <summary>A learning whose tally may be incomplete.</summary>
    public static LearningCheck Limited(DateTimeOffset asOf) => new(null, null, asOf);

    /// <summary>A learning read while an aggregates reset is in progress (<see cref="EvidenceUnavailable"/>).</summary>
    public static LearningCheck Unavailable(DateTimeOffset asOf) => new(null, null, asOf) { EvidenceUnavailable = true };
}
