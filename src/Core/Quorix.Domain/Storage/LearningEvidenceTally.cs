// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// A learning's counted evidence in one context, maintained by <see cref="ILearningEvidenceStore"/> as retrospectives
/// are linked, banned and restored: every figure the lifecycle rules read, so a status is computed in O(1).
/// </summary>
/// <param name="Supporting">Counted supporting retrospectives.</param>
/// <param name="Contradicting">Counted contradicting retrospectives.</param>
/// <param name="SupportingOwners">Distinct owners among the counted supporting retrospectives.</param>
/// <param name="SupportingInstruments">Distinct instruments among them.</param>
/// <param name="SupportingPeriods">Distinct evidence periods among them.</param>
/// <param name="Owners">Distinct owners among all counted retrospectives, either stance.</param>
/// <param name="LatestSupportAt">The newest counted supporting retrospective's time; null when none counts.</param>
public sealed record LearningEvidenceTally(
    int Supporting,
    int Contradicting,
    int SupportingOwners,
    int SupportingInstruments,
    int SupportingPeriods,
    int Owners,
    DateTimeOffset? LatestSupportAt)
{
    /// <summary>No counted evidence.</summary>
    public static LearningEvidenceTally Empty { get; } = new(0, 0, 0, 0, 0, 0, null);

    /// <summary>
    /// The tally of exactly <paramref name="counted"/>: the reference every store's incremental tally must equal.
    /// </summary>
    public static LearningEvidenceTally Of(IEnumerable<EvidenceDecision> counted)
    {
        ArgumentNullException.ThrowIfNull(counted);
        EvidenceDecision[] all = [.. counted.Where(d => d.Counted)];
        EvidenceDecision[] supporting = [.. all.Where(d => d.Supports)];
        return new LearningEvidenceTally(
            supporting.Length,
            all.Length - supporting.Length,
            supporting.Select(d => d.OwnerId).Distinct().Count(),
            supporting.Select(d => d.Instrument).Distinct().Count(),
            supporting.Select(d => d.Period).Distinct().Count(),
            all.Select(d => d.OwnerId).Distinct().Count(),
            supporting.Length == 0 ? null : supporting.Max(d => d.At));
    }
}
