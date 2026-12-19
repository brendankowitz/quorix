// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Scoring.Learnings;

/// <summary>
/// Decides a learning's status in one context from the retrospectives linked to it there (INV-9).
/// Relevance votes are not an input: they affect <see cref="Prominence"/> only, never status.
/// </summary>
/// <remarks>
/// Evidence with zero weight and evidence dated after <c>asOf</c> are ignored. A retrospective ID that
/// appears more than once counts once if every copy is identical; copies that differ (for example one
/// supporting and one contradicting) are rejected, so the result never depends on input order.
/// The rules are applied in this order; the first that matches decides:
/// <list type="number">
/// <item><description><b>Untested</b>: no supporting and no contradicting retrospective.</description></item>
/// <item><description><b>Retired</b>: weighted contradiction exceeds weighted support, or every supporting
/// retrospective has lapsed (or there is none): support dated t lapses at t plus 24 calendar months
/// (<see cref="SupportLapsesAt"/>).</description></item>
/// <item><description><b>Contested</b>: contradiction reaches half of support (2 × contradiction ≥ support, contradiction &gt; 0).
/// The tie, support exactly twice contradiction, is Contested.</description></item>
/// <item><description><b>Adopted</b>: supporting retrospectives from at least 3 distinct owners (6 for a permissive learning),
/// covering at least 3 distinct instruments or at least 3 distinct calendar quarters, with support ≥ 2 × contradiction.</description></item>
/// <item><description><b>Hypothesis</b>: anything else with support, including three or more supporting retrospectives
/// that do not yet meet the adoption bar.</description></item>
/// </list>
/// Retired outranks Contested because contradiction above support implies contradiction above half of it.
/// Contested outranks Adopted: once contradiction reaches half of support the 2× rule fails anyway.
/// </remarks>
public static class LearningLifecycle
{
    /// <summary>Distinct owners needed to adopt a conservative learning.</summary>
    public const int ConservativeOwners = 3;

    /// <summary>Distinct owners needed to adopt a permissive learning.</summary>
    public const int PermissiveOwners = 6;

    /// <summary>Distinct instruments, or distinct periods, needed to adopt.</summary>
    public const int Coverage = 3;

    /// <summary>Months without support after which a learning retires.</summary>
    public const int SupportLapseMonths = LearningEvidenceTally.SupportLapseMonths;

    /// <summary>
    /// When support dated <paramref name="at"/> stops counting towards keeping a learning alive: the same
    /// instant <see cref="SupportLapseMonths"/> calendar months on (a 29 February date clamps to 28 February).
    /// The lapse is computed forward from the evidence, so each retrospective has exactly one lapse instant.
    /// </summary>
    public static DateTimeOffset SupportLapsesAt(DateTimeOffset at) => LearningEvidenceTally.LapseOf(at);

    /// <summary>
    /// Whether support dated <paramref name="at"/> has lapsed as of <paramref name="asOf"/>: the one lapse
    /// rule. Once true it stays true for every later <paramref name="asOf"/>, which subtracting months from
    /// <paramref name="asOf"/> would not guarantee (28 February less 24 months, and 29 February less 24 months,
    /// are the same date).
    /// </summary>
    public static bool HasLapsed(DateTimeOffset at, DateTimeOffset asOf) => asOf >= SupportLapsesAt(at);

    /// <summary>Distinct owners needed to adopt a learning of <paramref name="direction"/>.</summary>
    public static int OwnersRequired(LearningDirection direction) => direction switch
    {
        LearningDirection.Conservative => ConservativeOwners,
        LearningDirection.Permissive => PermissiveOwners,
        _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown learning direction."),
    };

    /// <summary>
    /// The evidence <see cref="Evaluate(LearningDirection, IEnumerable{RetroEvidence}, DateTimeOffset)"/> counts as of <paramref name="asOf"/>: each retrospective once, with a
    /// positive weight, dated at or before <paramref name="asOf"/>. Reads that show figures beside a status
    /// (owners, excerpts) take them from this, with the same <paramref name="asOf"/>, so they agree with it.
    /// </summary>
    /// <exception cref="ArgumentException">One retrospective ID appears with different details.</exception>
    public static IReadOnlyList<RetroEvidence> Counted(IEnumerable<RetroEvidence> evidence, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        List<RetroEvidence> distinct = [];
        foreach (IGrouping<Domain.Identifiers.QxId, RetroEvidence> copies in evidence.GroupBy(e => e.RetrospectiveId))
        {
            RetroEvidence first = copies.First();
            if (copies.Any(c => c != first))
            {
                throw new ArgumentException($"Retrospective {copies.Key} appears more than once with different details; pass each retrospective once.", nameof(evidence));
            }

            distinct.Add(first);
        }

        return [.. distinct.Where(e => e.Weight > 0 && e.At <= asOf)];
    }

    /// <summary>Evaluates the status in one context.</summary>
    /// <exception cref="ArgumentException">One retrospective ID appears with different details.</exception>
    public static LearningAssessment Evaluate(LearningDirection direction, IEnumerable<RetroEvidence> evidence, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        int ownersRequired = OwnersRequired(direction);
        IReadOnlyList<RetroEvidence> counted = Counted(evidence, asOf);
        List<RetroEvidence> supporting = [.. counted.Where(e => e.Stance == EvidenceStance.Supports)];
        List<RetroEvidence> contradicting = [.. counted.Where(e => e.Stance == EvidenceStance.Contradicts)];

        double support = supporting.Sum(e => e.Weight);
        double contradiction = contradicting.Sum(e => e.Weight);
        int owners = supporting.Select(e => e.OwnerId).Distinct().Count();
        int instruments = supporting.Select(e => e.Instrument).Distinct().Count();
        int periods = supporting.Select(e => e.Period).Distinct().Count();
        bool supportLapsed = supporting.All(e => HasLapsed(e.At, asOf));
        (LearningStatus status, string reason) = Decide(ownersRequired, counted.Count, support, contradiction, owners, instruments, periods, supportLapsed);
        return new LearningAssessment(
            status, supporting.Count, contradicting.Count, owners, instruments, periods, support, contradiction, reason);
    }

    /// <summary>
    /// Evaluates the status in one context from the maintained aggregate of its counted evidence, each retrospective
    /// weighing 1, exactly as <see cref="Evaluate(LearningDirection, IEnumerable{RetroEvidence}, DateTimeOffset)"/>
    /// decides it from the same retrospectives: the aggregate keeps every figure the rules read (counts, distinct
    /// owners, instruments and periods among supporting evidence, and the latest lapse among the supporting evidence).
    /// The tally must hold only evidence eligible at <paramref name="asOf"/> (<see cref="ILearningEvidenceStore.GetTallyAsync"/>
    /// reads it so): evidence dated later does not count yet.
    /// </summary>
    /// <exception cref="ArgumentException">The tally counts evidence dated after <paramref name="asOf"/>.</exception>
    public static LearningAssessment Evaluate(LearningDirection direction, LearningEvidenceTally tally, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(tally);
        if (tally.NewestAt > asOf)
        {
            throw new ArgumentException("The tally counts evidence dated after the evaluation time; read it as of that time.", nameof(tally));
        }

        int ownersRequired = OwnersRequired(direction);
        bool supportLapsed = tally.SupportLapsesAt is not { } lapses || asOf >= lapses;
        (LearningStatus status, string reason) = Decide(
            ownersRequired,
            tally.Supporting + tally.Contradicting,
            tally.Supporting,
            tally.Contradicting,
            tally.SupportingOwners,
            tally.SupportingInstruments,
            tally.SupportingPeriods,
            supportLapsed);
        return new LearningAssessment(
            status, tally.Supporting, tally.Contradicting, tally.SupportingOwners, tally.SupportingInstruments, tally.SupportingPeriods, tally.Supporting, tally.Contradicting, reason);
    }

    // The rules, in order; the first that matches decides. supportLapsed is true when every supporting retrospective
    // has lapsed, or there is none.
    private static (LearningStatus Status, string Reason) Decide(
        int ownersRequired, int counted, double support, double contradiction, int owners, int instruments, int periods, bool supportLapsed)
    {
        if (counted == 0)
        {
            return (LearningStatus.Untested, "No retrospective in this context has tested this learning.");
        }

        if (contradiction > support)
        {
            return (LearningStatus.Retired, "Contradicting evidence outweighs supporting evidence in this context.");
        }

        if (supportLapsed)
        {
            return (LearningStatus.Retired, $"No supporting evidence in this context for {SupportLapseMonths} months.");
        }

        if (contradiction > 0 && contradiction * 2 >= support)
        {
            return (LearningStatus.Contested, "Contradicting evidence has reached half of the supporting evidence in this context.");
        }

        if (owners >= ownersRequired && Math.Max(instruments, periods) >= Coverage && support >= 2 * contradiction)
        {
            return (LearningStatus.Adopted, $"Supported by {owners} owners across {Math.Max(instruments, periods)} instruments or periods in this context.");
        }

        return (LearningStatus.Hypothesis,
            $"Unproven: adoption needs supporting retrospectives from {ownersRequired} owners covering {Coverage} instruments or periods; it has {owners} owners and {Math.Max(instruments, periods)}.");
    }

    /// <summary>
    /// When the learning's current run of <see cref="LearningStatus.Adopted"/> began, on the same evidence
    /// <see cref="Evaluate(LearningDirection, IEnumerable{RetroEvidence}, DateTimeOffset)"/> counts as of <paramref name="asOf"/>; null when it is not adopted then. The
    /// status can change only when a retrospective starts to count or when a supporting one lapses, so the
    /// run is found by evaluating at those instants, newest first, until one is not adopted.
    /// </summary>
    /// <exception cref="ArgumentException">One retrospective ID appears with different details.</exception>
    public static DateTimeOffset? AdoptedSince(LearningDirection direction, IEnumerable<RetroEvidence> evidence, DateTimeOffset asOf)
    {
        IReadOnlyList<RetroEvidence> counted = Counted(evidence, asOf);
        if (Evaluate(direction, counted, asOf).Status != LearningStatus.Adopted)
        {
            return null;
        }

        DateTimeOffset[] changes =
        [
            .. counted.Select(e => e.At)
                .Concat(counted.Where(e => e.Stance == EvidenceStance.Supports).Select(e => SupportLapsesAt(e.At)))
                .Where(t => t <= asOf)
                .Distinct()
                .OrderDescending(),
        ];
        DateTimeOffset since = asOf;
        foreach (DateTimeOffset change in changes)
        {
            if (Evaluate(direction, counted, change).Status != LearningStatus.Adopted)
            {
                break;
            }

            since = change;
        }

        return since;
    }

    /// <summary>
    /// Evaluates status and prominence together. The status is exactly <see cref="Evaluate(LearningDirection, IEnumerable{RetroEvidence}, DateTimeOffset)"/>'s: the votes
    /// change only the prominence.
    /// </summary>
    public static LearningContextView Assess(
        LearningDirection direction,
        IEnumerable<RetroEvidence> evidence,
        IEnumerable<CastVote> votes,
        DateTimeOffset asOf)
    {
        LearningAssessment assessment = Evaluate(direction, evidence, asOf);
        return new LearningContextView(assessment, Prominence.Compute(assessment.Status, votes));
    }
}
