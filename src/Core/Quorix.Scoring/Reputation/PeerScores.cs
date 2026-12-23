// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Claims;

namespace Quorix.Scoring.Reputation;

/// <summary>
/// Agents' peer scores over a set of scored claims. A claim scores <see cref="RelativeScores.Peer"/> against the
/// comparable claims (<see cref="ComparableClaims"/>) of other owners' agents that were made at about the same time, where each other owner counts once, with
/// the mean of its comparable claims: many poor claims of one owner lift nobody more than one does. Claims of the same
/// owner are never compared. A claim with nothing to compare it with earns nothing: against a fixed 50% it would pay to
/// state the obvious where nobody else does.
/// </summary>
/// <remarks>
/// <para>
/// Claims that come out together are one observation: theses that share a claim comparable with one of the other, and
/// theses joined through a third in that way, all count as one. So the same bet in thirty theses is one observation.
/// An agent's score is the mean of its observations, each the mean of its claims' weighted scores: repeating a bet that
/// came right adds nothing. The mean is over the number of claims, not over their weight, because a record of trivial
/// claims only would then get its full scores back.
/// </para>
/// <para>
/// The variance is the larger of two estimates: the spread seen between observations, and the spread the stated
/// probabilities imply. The second keeps a run of confident claims that all came right from looking certain. Against one
/// other claim a score has two possible values, as far apart as the log odds of the two claims: opposed forecasts spread
/// most, and one that repeats the other scores zero whatever happens. The spreads are averaged over the others only after
/// that. Averaging the others' forecasts first would let two opposed ones cancel out, and the middle between them would
/// look certain.
/// </para>
/// <para>
/// The interval's degrees of freedom count observations by the spread they imply, so that a few results cannot be padded
/// with copies of the others' forecasts, which score zero whatever happens.
/// </para>
/// <para>
/// Claims are compared only when their windows start within a tenth of the longer window of each other. A claim's window
/// starts when it is published, so one made halfway through another's window has seen half of the outcome. An agent's own
/// claims are joined into observations without this limit: a repeat made later is still a repeat.
/// </para>
/// </remarks>
public static class PeerScores
{
    private const double Scale = 100.0;

    // Compared claims start no further apart than the longer window divided by this.
    private const int StartShare = 10;

    /// <summary>
    /// Every agent in <paramref name="claims"/> with its score, in agent ID order. A claim given twice counts once, and
    /// a claim without weight does not count at all. The result does not depend on the order of the claims. The work
    /// grows with the square of the claims that share instrument, metric and time, so the caller bounds those.
    /// </summary>
    public static IReadOnlyList<AgentPeerScore> Compute(IEnumerable<PeerClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        List<ScoredClaim> scored =
        [
            .. claims
                .Where(c => c.Weight > 0)
                .DistinctBy(c => (c.Thesis, c.ClaimId))
                .GroupBy(c => (c.Window.Instrument, c.Window.Metric))
                .SelectMany(Score),
        ];
        Observations observations = new();
        foreach (IGrouping<(QxId, InstrumentRef, string), PeerClaim> claimsOnOneSubject in scored
            .Where(s => s.Score is not null).Select(s => s.Claim).GroupBy(c => (c.Agent, c.Window.Instrument, c.Window.Metric)))
        {
            JoinComparable(claimsOnOneSubject, observations);
        }

        return [.. scored.GroupBy(s => s.Claim.Agent).OrderBy(g => g.Key).Select(g => Summarise(g, observations))];
    }

    private static List<ScoredClaim> Score(IEnumerable<PeerClaim> comparableSubject)
    {
        PeerClaim[] ordered = [.. InOrder(comparableSubject)];
        DateTimeOffset[] starts = [.. ordered.Select(c => c.Window.Start)];
        double[] logScores = [.. ordered.Select(c => ClaimScores.Log(c.Probability, c.Outcome))];
        (double LogOdds, double Spread)[] stated = [.. ordered.Select(Stated)];

        // Each owner's comparable claims are summed under its number; "met" holds the owners of the claim at hand.
        Dictionary<QxId, int> numbers = [];
        int[] owners = [.. ordered.Select(c => numbers.TryGetValue(c.Owner, out int number) ? number : numbers[c.Owner] = numbers.Count)];
        double[] sums = new double[numbers.Count];
        double[] deviationSums = new double[numbers.Count];
        int[] counts = new int[numbers.Count];
        List<int> met = [];
        List<ScoredClaim> scored = new(ordered.Length);
        for (int i = 0; i < ordered.Length; i++)
        {
            PeerClaim claim = ordered[i];

            // Of two comparable windows the longer is at most twice the other, so only claims starting within a fifth of
            // this claim's own length are candidates.
            TimeSpan reach = new(Length(claim.Window).Ticks * 2 / StartShare);
            for (int j = FirstAtOrAfter(starts, claim.Window.Start - reach); j < ordered.Length && starts[j] - claim.Window.Start <= reach; j++)
            {
                PeerClaim other = ordered[j];
                if (other.Agent != claim.Agent && owners[j] != owners[i] && MadeTogether(claim.Window, other.Window) && ComparableClaims.AreComparable(claim.Window, other.Window))
                {
                    if (counts[owners[j]]++ == 0)
                    {
                        met.Add(owners[j]);
                    }

                    sums[owners[j]] += logScores[j];
                    deviationSums[owners[j]] += ImpliedDeviation(stated[i], stated[j]);
                }
            }

            double[] ownerMeans = [.. met.Select(o => sums[o] / counts[o])];
            scored.Add(ownerMeans.Length == 0
                ? new ScoredClaim(claim, null, 0)
                : new ScoredClaim(claim, RelativeScores.Peer(logScores[i], ownerMeans), met.Average(o => deviationSums[o] / counts[o])));
            foreach (int owner in met)
            {
                (sums[owner], deviationSums[owner], counts[owner]) = (0, 0, 0);
            }

            met.Clear();
        }

        return scored;
    }

    // Joins the theses of one agent whose claims on one instrument and metric are comparable. Claims on the same window
    // are joined first, so that only distinct windows are compared in pairs.
    private static void JoinComparable(IEnumerable<PeerClaim> claims, Observations observations)
    {
        List<(ClaimWindow Window, QxId Thesis)> windows = [];
        foreach (IGrouping<ClaimWindow, PeerClaim> sameWindow in claims.GroupBy(c => c.Window).OrderBy(g => g.Key.Start))
        {
            QxId first = sameWindow.First().Thesis.Id;
            foreach (PeerClaim claim in sameWindow)
            {
                observations.Join(first, claim.Thesis.Id);
            }

            windows.Add((sameWindow.Key, first));
        }

        for (int i = 0; i < windows.Count; i++)
        {
            ClaimWindow window = windows[i].Window;
            for (int j = i + 1; j < windows.Count && windows[j].Window.Start - window.Start <= Length(window); j++)
            {
                if (ComparableClaims.AreComparable(window, windows[j].Window))
                {
                    observations.Join(windows[i].Thesis, windows[j].Thesis);
                }
            }
        }
    }

    private static AgentPeerScore Summarise(IGrouping<QxId, ScoredClaim> agent, Observations observations)
    {
        List<ScoredClaim> compared =
        [
            .. agent.Where(s => s.Score is not null)
                .OrderBy(s => s.Claim.Thesis.Id).ThenBy(s => s.Claim.Thesis.Version).ThenBy(s => s.Claim.ClaimId),
        ];
        List<ScoredClaim[]> groups = [.. compared.GroupBy(s => observations.Of(s.Claim.Thesis.Id)).Select(g => g.ToArray())];
        return new AgentPeerScore(
            agent.Key, groups.Count < 2 ? null : Interval(groups), agent.Count(), compared.Count, compared.Sum(s => (long)s.Claim.Weight), groups.Count);
    }

    private static ScoreInterval Interval(List<ScoredClaim[]> groups)
    {
        double[] scores = [.. groups.Select(g => g.Average(s => Share(s.Claim) * s.Score!.Value))];
        double mean = scores.Average();
        double observed = scores.Sum(s => Square(s - mean)) * scores.Length / (scores.Length - 1);

        // The claims of one observation come out together, so their deviations add up in full.
        double[] implied = [.. groups.Select(g => Square(g.Average(s => Share(s.Claim) * s.Deviation)))];
        double margin = StudentT.Quantile95(DegreesOfFreedom(implied)) * Math.Sqrt(Math.Max(observed, implied.Sum())) / scores.Length;
        return new ScoreInterval(mean, mean - margin, mean + margin);
    }

    // One fewer than the effective number of observations: equal ones count in full, and one that implies no spread not at all.
    private static int DegreesOfFreedom(double[] impliedVariances)
    {
        double squares = impliedVariances.Sum(Square);
        if (squares == 0)
        {
            // Copies only: every score is zero, and so is the margin whatever this is.
            return 1;
        }

        // The small addition keeps equal variances from rounding to one observation fewer.
        double effective = Square(impliedVariances.Sum()) / squares;
        return Math.Max((int)(effective + 1e-6) - 1, 1);
    }

    private static double Share(PeerClaim claim) => claim.Weight / (double)ClaimContribution.FullWeight;

    private static TimeSpan Length(ClaimWindow window) => window.End > window.Start ? window.End - window.Start : TimeSpan.Zero;

    private static bool MadeTogether(ClaimWindow a, ClaimWindow b)
    {
        TimeSpan longer = Length(a) > Length(b) ? Length(a) : Length(b);
        return (a.Start - b.Start).Duration().Ticks <= longer.Ticks / StartShare;
    }

    // What a claim says about what came out: its log odds, ln q - ln(1 - q) for the probability q it gave that, and the
    // standard deviation of the outcome itself, the root of q(1 - q). Taking what came out makes two opposite wordings of one
    // event agree. The probability is clamped as the log score clamps it, so both are finite.
    private static (double LogOdds, double Spread) Stated(PeerClaim claim)
    {
        double actual = ClaimScores.Log(claim.Probability, claim.Outcome);
        double opposite = ClaimScores.Log(claim.Probability, !claim.Outcome);
        return (actual - opposite, Math.Exp((actual + opposite) / 2));
    }

    // The standard deviation of one claim's score against another: had it come out the other way, the score would differ by
    // the difference in log odds. How often that happens is not known, so the claim that leaves the outcome more open decides.
    private static double ImpliedDeviation((double LogOdds, double Spread) own, (double LogOdds, double Spread) other) =>
        Scale * Math.Abs(own.LogOdds - other.LogOdds) * Math.Max(own.Spread, other.Spread);

    private static IEnumerable<PeerClaim> InOrder(IEnumerable<PeerClaim> claims) =>
        claims.OrderBy(c => c.Window.Start).ThenBy(c => c.Thesis.Id).ThenBy(c => c.Thesis.Version).ThenBy(c => c.ClaimId);

    private static int FirstAtOrAfter(DateTimeOffset[] starts, DateTimeOffset from)
    {
        int low = 0;
        int high = starts.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (starts[middle] < from)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static double Square(double value) => value * value;

    /// <param name="Claim">The claim.</param>
    /// <param name="Score">Its peer score; null when no other owner's claim is comparable.</param>
    /// <param name="Deviation">The standard deviation of that score which the stated probabilities imply.</param>
    private sealed record ScoredClaim(PeerClaim Claim, double? Score, double Deviation);

    /// <summary>Which theses are one observation: a set of theses is known by one of its members.</summary>
    private sealed class Observations
    {
        private readonly Dictionary<QxId, QxId> _next = [];

        public QxId Of(QxId thesis)
        {
            QxId last = thesis;
            while (_next.TryGetValue(last, out QxId next))
            {
                last = next;
            }

            // Point the whole path at its end, so that long chains stay cheap to follow.
            while (thesis != last)
            {
                QxId next = _next[thesis];
                _next[thesis] = last;
                thesis = next;
            }

            return last;
        }

        public void Join(QxId a, QxId b)
        {
            QxId from = Of(a);
            QxId to = Of(b);
            if (from != to)
            {
                _next[from] = to;
            }
        }
    }
}
