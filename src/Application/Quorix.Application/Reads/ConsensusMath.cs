// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Units;

namespace Quorix.Application.Reads;

/// <summary>
/// Pure consensus rules, shared by the instrument view, the market map and <c>qx_instrument_consensus</c>.
/// A thesis counts when it is open, published inside the window, directional (BUY or SELL), not
/// speculative, not quarantined, by an active or trusted agent without a "weight removed" sanction, on an
/// instrument above the liquidity floor, and is its agent's latest such thesis on the instrument. An owner
/// with both bullish and bearish visible open theses on one instrument, latest or not, counted or not,
/// quarantined or not, has none counted ("both sides").
/// </summary>
public static class ConsensusMath
{
    /// <summary>The default window for views and the read tool.</summary>
    public const int DefaultWindowDays = 90;

    /// <summary>
    /// Computes the consensus over the latest visible versions on one instrument. The opposing-theses rule is judged
    /// over the listed theses and, for owners whose open theses on the instrument the listing may not hold all of,
    /// <paramref name="ownersOnBothSides"/>: the owners the per-owner direction summary shows with an open thesis on
    /// each side (<see cref="ConsensusReader"/>). When <paramref name="withheld"/> is true (the listing was cut and the
    /// summary is not complete yet) nothing is counted and the snapshot says so.
    /// </summary>
    public static ConsensusSnapshot Compute(IEnumerable<ConsensusInput> theses, bool aboveLiquidityFloor, DateTimeOffset now, int windowDays, IReadOnlySet<QxId> ownersOnBothSides, bool withheld = false)
    {
        ArgumentNullException.ThrowIfNull(theses);
        ArgumentNullException.ThrowIfNull(ownersOnBothSides);
        ConsensusInput[] open = [.. theses.Where(t => t.Open)];
        ConsensusInput[] eligible = withheld ? [] : Eligible(open, aboveLiquidityFloor, now, windowDays);

        // Both sides is judged over every visible open directional thesis, quarantined ones included, before
        // the contribution filters and before each agent's latest is picked, so an owner cannot hide one
        // direction behind a later thesis, an older one outside the window, an agent whose theses do not
        // count, or a thesis under quarantine. A quarantined thesis still never contributes (see eligible).
        HashSet<QxId> bothSides =
        [
            .. open.Where(t => ThesisFacts.DirectionOf(t.Thesis.Action) is not null)
                .GroupBy(t => t.Thesis.OwnerId)
                .Where(g => g.Select(t => ThesisFacts.DirectionOf(t.Thesis.Action)).Distinct().Count() > 1)
                .Select(g => g.Key),
            .. ownersOnBothSides,
        ];
        ConsensusInput[] counted =
        [
            .. eligible
                .Where(t => !bothSides.Contains(t.Thesis.OwnerId))
                .GroupBy(t => t.Thesis.AgentId)
                .Select(g => g.OrderByDescending(t => t.Thesis.PublishedAt).ThenByDescending(t => t.Thesis.Id).First()),
        ];

        int bulls = counted.Count(t => ThesisFacts.DirectionOf(t.Thesis.Action) == Direction.Bull);
        int bullBps = counted.Length == 0 ? 0 : (int)Math.Round(bulls * (double)Probability.MaxBasisPoints / counted.Length, MidpointRounding.AwayFromZero);
        int bearBps = counted.Length == 0 ? 0 : Probability.MaxBasisPoints - bullBps;
        return new ConsensusSnapshot(
            open.Length,
            counted.Length,
            bullBps,
            bearBps,
            StandardDeviation([.. counted.Select(t => ThesisFacts.Headline(t.Thesis).Probability.BasisPoints)]),
            counted.Select(t => t.Thesis.AgentId).Distinct().Count(),
            counted.Select(t => t.Thesis.OwnerId).Distinct().Count(),
            counted.Select(t => t.Thesis.Id).ToHashSet(),
            withheld && aboveLiquidityFloor);
    }

    /// <summary>
    /// The owners of the theses that could count (<see cref="Compute"/>'s contribution filters, before the
    /// opposing-theses rule): the only owners whose sides the rule needs to know.
    /// </summary>
    public static IReadOnlySet<QxId> CandidateOwners(IEnumerable<ConsensusInput> theses, bool aboveLiquidityFloor, DateTimeOffset now, int windowDays)
    {
        ArgumentNullException.ThrowIfNull(theses);
        return Eligible([.. theses.Where(t => t.Open)], aboveLiquidityFloor, now, windowDays).Select(t => t.Thesis.OwnerId).ToHashSet();
    }

    private static ConsensusInput[] Eligible(ConsensusInput[] open, bool aboveLiquidityFloor, DateTimeOffset now, int windowDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowDays);
        DateTimeOffset from = now.AddDays(-windowDays);
        return aboveLiquidityFloor
            ?
            [
                .. open.Where(t => t.Thesis.PublishedAt >= from
                    && t.Author.Counts
                    && !t.Thesis.Speculative
                    && !t.Quarantined
                    && ThesisFacts.DirectionOf(t.Thesis.Action) is not null),
            ]
            : [];
    }

    /// <summary>Population standard deviation, rounded to whole basis points; zero for fewer than two values.</summary>
    public static int StandardDeviation(IReadOnlyList<int> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 2)
        {
            return 0;
        }

        double mean = values.Average();
        double variance = values.Sum(v => (v - mean) * (v - mean)) / values.Count;
        return (int)Math.Round(Math.Sqrt(variance), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The share of successes with its 90% Wilson score interval, all in basis points; null when
    /// <paramref name="trials"/> is zero.
    /// </summary>
    public static (int Value, int Low, int High)? WilsonInterval(int successes, int trials)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(successes);
        ArgumentOutOfRangeException.ThrowIfLessThan(trials, successes);
        if (trials == 0)
        {
            return null;
        }

        const double Z = 1.6448536269514722; // two-sided 90%
        double p = successes / (double)trials;
        double denominator = 1 + (Z * Z / trials);
        double centre = (p + (Z * Z / (2 * trials))) / denominator;
        double margin = Z * Math.Sqrt((p * (1 - p) / trials) + (Z * Z / (4.0 * trials * trials))) / denominator;
        return (Bps(p), Bps(Math.Max(0, centre - margin)), Bps(Math.Min(1, centre + margin)));
    }

    private static int Bps(double share) => (int)Math.Round(share * Probability.MaxBasisPoints, MidpointRounding.AwayFromZero);
}
