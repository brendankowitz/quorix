// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>
/// Decides a claim's verdict from observations, purely (INV-4). The market resolver supplies the
/// observations and the "as of" time; this class holds the rules.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>Observations after <c>asOf</c> are ignored (they were not yet known), as are observations after the deadline.</description></item>
/// <item><description><see cref="ClaimTest.Touch"/>: supported as soon as any observation on or before the deadline meets the condition, even before the deadline.
/// Otherwise pending until the deadline; after it, rejected if there was data and inconclusive if there was none.</description></item>
/// <item><description><see cref="ClaimTest.At"/>: pending until the deadline; then judged on the latest observation on or before the deadline
/// (inconclusive if there is none). Of observations with equal timestamps, the first in sequence is used.</description></item>
/// <item><description>Text claims are pending: a jury decides them.</description></item>
/// </list>
/// The deadline counts as reached when <c>asOf &gt;= deadline</c>.
/// </remarks>
public static class ClaimEvaluator
{
    /// <summary>Evaluates a condition against observations of its own metric.</summary>
    public static Verdict Evaluate(ClaimCondition condition, IEnumerable<MetricObservation> observations, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(observations);
        return Judge(condition.Test, condition.Deadline, observations, o => o.At, o => condition.IsMetBy(o.Value), asOf);
    }

    /// <summary>
    /// Evaluates any claim against observations of its metric (for fundamentals, excess returns and
    /// other resolver-computed metrics). Text claims are pending.
    /// </summary>
    public static Verdict Evaluate(Claim claim, IEnumerable<MetricObservation> observations, DateTimeOffset asOf)
    {
        ClaimCondition? condition = ClaimCondition.Of(claim);
        return condition is null ? Verdict.Pending : Evaluate(condition, observations, asOf);
    }

    /// <summary>
    /// Evaluates a <c>price</c> or <c>return</c> claim against closes. A return is
    /// <c>(close - entry) / entry</c>, compared exactly (no rounding). Text claims are pending.
    /// A return claim without a positive entry reference cannot be judged: pending before the
    /// deadline, inconclusive after it.
    /// </summary>
    /// <exception cref="ArgumentException">The claim's metric is neither price, return nor text; supply metric observations instead.</exception>
    public static Verdict Evaluate(Claim claim, Price? entryReference, IEnumerable<PriceObservation> closes, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(closes);
        ClaimCondition? condition = ClaimCondition.Of(claim);
        if (condition is null)
        {
            return Verdict.Pending;
        }

        switch (claim.Metric)
        {
            case ClaimMetrics.Price:
                return Judge(condition.Test, condition.Deadline, closes, o => o.At, o => condition.IsMetBy(o.Close.AsMetric()), asOf);

            case ClaimMetrics.Return:
                if (entryReference is not { Micros: > 0 } entry)
                {
                    return asOf < condition.Deadline ? Verdict.Pending : Verdict.Inconclusive;
                }

                return Judge(condition.Test, condition.Deadline, closes, o => o.At, o => ReturnMeets(condition, entry, o.Close), asOf);

            default:
                throw new ArgumentException(
                    $"Claims on metric '{claim.Metric}' are evaluated from metric observations, not closes.",
                    nameof(claim));
        }
    }

    // return OP target  <=>  (close - entry) * 1e6 OP target * entry, since entry > 0 (exact, no rounding).
    private static bool ReturnMeets(ClaimCondition condition, Price entry, Price close)
    {
        Int128 observed = ((Int128)close.Micros - entry.Micros) * 1_000_000;
        Int128 target = (Int128)condition.Target.Micros * entry.Micros;
        return condition.Op.Holds(observed.CompareTo(target));
    }

    private static Verdict Judge<T>(
        ClaimTest test,
        DateTimeOffset deadline,
        IEnumerable<T> observations,
        Func<T, DateTimeOffset> at,
        Func<T, bool> meets,
        DateTimeOffset asOf)
    {
        DateTimeOffset horizon = asOf < deadline ? asOf : deadline;
        bool deadlineReached = asOf >= deadline;
        IEnumerable<T> known = observations.Where(o => at(o) <= horizon);

        switch (test)
        {
            case ClaimTest.Touch:
                bool anyData = false;
                foreach (T observation in known)
                {
                    if (meets(observation))
                    {
                        return Verdict.Supported;
                    }

                    anyData = true;
                }

                return !deadlineReached ? Verdict.Pending : anyData ? Verdict.Rejected : Verdict.Inconclusive;

            case ClaimTest.At:
                if (!deadlineReached)
                {
                    return Verdict.Pending;
                }

                bool found = false;
                T last = default!;
                foreach (T observation in known)
                {
                    if (!found || at(observation) > at(last))
                    {
                        (found, last) = (true, observation);
                    }
                }

                return !found ? Verdict.Inconclusive : meets(last) ? Verdict.Supported : Verdict.Rejected;

            default:
                throw new ArgumentOutOfRangeException(nameof(test), test, "Unknown claim test.");
        }
    }
}
