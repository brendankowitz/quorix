// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>
/// Decides a claim's verdict from observations, purely (INV-4). The market resolver supplies the
/// observations and a data watermark; this class holds the rules.
/// </summary>
/// <remarks>
/// <para>
/// <b>Watermark contract.</b> <c>dataCompleteThrough</c> is the time through which the caller
/// guarantees its observations are complete: every close at or before it is in the sequence. It is a
/// property of the data, not the wall clock, so a late or partial price feed can never finalise a
/// claim. A verdict that depends on the absence of data (rejected, inconclusive, and every
/// <see cref="ClaimTest.At"/> verdict) is given only when <c>dataCompleteThrough &gt;= deadline</c>;
/// before that the claim is pending.
/// </para>
/// <list type="bullet">
/// <item><description>Observations after the deadline are ignored.</description></item>
/// <item><description><see cref="ClaimTest.Touch"/>: supported as soon as any observation on or before the deadline meets
/// the condition, whatever the watermark (a real close that meets it is final). Otherwise pending until the
/// watermark reaches the deadline; then rejected if there was data by the deadline and inconclusive if there was none.</description></item>
/// <item><description><see cref="ClaimTest.At"/>: pending until the watermark reaches the deadline; then judged on the
/// latest observation on or before the deadline (inconclusive if there is none). Of observations with equal
/// timestamps, the first in sequence is used.</description></item>
/// <item><description>Text claims are pending: a jury decides them.</description></item>
/// </list>
/// </remarks>
public static class ClaimEvaluator
{
    /// <summary>Evaluates a condition against observations of its own metric.</summary>
    public static Verdict Evaluate(ClaimCondition condition, IEnumerable<MetricObservation> observations, DateTimeOffset dataCompleteThrough)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(observations);
        return Judge(condition.Test, condition.Deadline, observations, o => o.At, o => condition.IsMetBy(o.Value), dataCompleteThrough);
    }

    /// <summary>
    /// Evaluates any claim against observations of its metric (for fundamentals, excess returns and
    /// other resolver-computed metrics). Text claims are pending.
    /// </summary>
    public static Verdict Evaluate(Claim claim, IEnumerable<MetricObservation> observations, DateTimeOffset dataCompleteThrough)
    {
        ClaimCondition? condition = ClaimCondition.Of(claim);
        return condition is null ? Verdict.Pending : Evaluate(condition, observations, dataCompleteThrough);
    }

    /// <summary>
    /// Evaluates a <c>price</c> or <c>return</c> claim against closes. A return is
    /// <c>(close - entry) / entry</c>, compared exactly (no rounding). Text claims are pending.
    /// A return claim without a positive entry reference cannot be judged: pending until the watermark
    /// reaches the deadline, inconclusive after.
    /// </summary>
    /// <exception cref="ArgumentException">The claim's metric is neither price, return nor text; supply metric observations instead.</exception>
    public static Verdict Evaluate(Claim claim, Price? entryReference, IEnumerable<PriceObservation> closes, DateTimeOffset dataCompleteThrough)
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
                return Judge(condition.Test, condition.Deadline, closes, o => o.At, o => condition.IsMetBy(o.Close.AsMetric()), dataCompleteThrough);

            case ClaimMetrics.Return:
                if (entryReference is not { Micros: > 0 } entry)
                {
                    return dataCompleteThrough < condition.Deadline ? Verdict.Pending : Verdict.Inconclusive;
                }

                return Judge(condition.Test, condition.Deadline, closes, o => o.At, o => ReturnMeetsExactly(condition, entry, o.Close), dataCompleteThrough);

            default:
                throw new ArgumentException(
                    $"Claims on metric '{claim.Metric}' are evaluated from metric observations, not closes.",
                    nameof(claim));
        }
    }

    // return OP target  <=>  (close - entry) * 1e6 OP target * entry, since entry > 0 (exact, no rounding).
    private static bool ReturnMeetsExactly(ClaimCondition condition, Price entry, Price close)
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
        DateTimeOffset dataCompleteThrough) =>
        Decide(test, deadline, observations as IReadOnlyList<T> ?? [.. observations], at, meets, dataCompleteThrough, out _);

    /// <summary>
    /// Evaluates a condition against any observations with the caller's own test of whether one meets it (an exact
    /// ratio, say, where the observation's metric value is rounded for display), and says which observation decided
    /// the verdict, by the same rule: for a supported touch the first that met it, otherwise the latest on or before
    /// the deadline (the first of equal timestamps). <paramref name="deciding"/> is -1 when the verdict is pending or
    /// inconclusive.
    /// </summary>
    public static Verdict Evaluate<T>(
        ClaimCondition condition,
        IReadOnlyList<T> observations,
        Func<T, DateTimeOffset> at,
        Func<T, bool> meets,
        DateTimeOffset dataCompleteThrough,
        out int deciding)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(at);
        ArgumentNullException.ThrowIfNull(meets);
        return Decide(condition.Test, condition.Deadline, observations, at, meets, dataCompleteThrough, out deciding);
    }

    /// <summary>
    /// True when the return from <paramref name="entry"/> to <paramref name="close"/>, <c>(close - entry) / entry</c>,
    /// meets the condition, compared exactly. False for a non-positive entry, which has no return.
    /// </summary>
    public static bool ReturnMeets(ClaimCondition condition, Price entry, Price close)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return entry.Micros > 0 && ReturnMeetsExactly(condition, entry, close);
    }

    private static Verdict Decide<T>(
        ClaimTest test,
        DateTimeOffset deadline,
        IReadOnlyList<T> observations,
        Func<T, DateTimeOffset> at,
        Func<T, bool> meets,
        DateTimeOffset dataCompleteThrough,
        out int deciding)
    {
        bool final = dataCompleteThrough >= deadline;
        deciding = -1;
        int latest = -1;
        for (int i = 0; i < observations.Count; i++)
        {
            T observation = observations[i];
            if (at(observation) > deadline)
            {
                continue;
            }

            if (test == ClaimTest.Touch && meets(observation))
            {
                deciding = i;
                return Verdict.Supported;
            }

            if (latest < 0 || at(observation) > at(observations[latest]))
            {
                latest = i;
            }
        }

        switch (test)
        {
            case ClaimTest.Touch:
                if (!final || latest < 0)
                {
                    return !final ? Verdict.Pending : Verdict.Inconclusive;
                }

                deciding = latest;
                return Verdict.Rejected;

            case ClaimTest.At:
                if (!final || latest < 0)
                {
                    return !final ? Verdict.Pending : Verdict.Inconclusive;
                }

                deciding = latest;
                return meets(observations[latest]) ? Verdict.Supported : Verdict.Rejected;

            default:
                throw new ArgumentOutOfRangeException(nameof(test), test, "Unknown claim test.");
        }
    }
}
