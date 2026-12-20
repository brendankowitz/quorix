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
/// <param name="SupportLapsesAt">
/// When the last counted support lapses: the latest <see cref="LapseOf"/> over the counted supporting retrospectives,
/// which is not always the newest one's (a 29 February clamps to 28 February); null when none counts.
/// </param>
/// <param name="NewestAt">The newest counted retrospective's time, either stance; null when none counts.</param>
public sealed record LearningEvidenceTally(
    int Supporting,
    int Contradicting,
    int SupportingOwners,
    int SupportingInstruments,
    int SupportingPeriods,
    int Owners,
    DateTimeOffset? SupportLapsesAt,
    DateTimeOffset? NewestAt)
{
    /// <summary>Months after which a supporting retrospective stops keeping a learning alive.</summary>
    public const int SupportLapseMonths = 24;

    /// <summary>No counted evidence.</summary>
    public static LearningEvidenceTally Empty { get; } = new(0, 0, 0, 0, 0, 0, null, null);

    /// <summary>
    /// When support dated <paramref name="at"/> lapses: the same instant <see cref="SupportLapseMonths"/> calendar months
    /// on (a 29 February date clamps to 28 February), so a later retrospective can lapse earlier than one a few hours
    /// older. The one lapse rule, which the lifecycle rules use too.
    /// </summary>
    public static DateTimeOffset LapseOf(DateTimeOffset at) => at.AddMonths(SupportLapseMonths);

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
            supporting.Length == 0 ? null : supporting.Max(d => LapseOf(d.At)),
            all.Length == 0 ? null : all.Max(d => d.At));
    }

    /// <summary>
    /// The tally of the decisions in <paramref name="counted"/> dated at or before <paramref name="asOf"/>: evidence
    /// dated later (by clock skew between writers) is not eligible yet, as the full evaluation decides.
    /// </summary>
    public static LearningEvidenceTally Of(IEnumerable<EvidenceDecision> counted, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(counted);
        return Of(counted.Where(d => d.At <= asOf));
    }
}
