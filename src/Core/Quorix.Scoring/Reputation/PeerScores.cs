// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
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
/// An agent's score is the sum of its compared claims' weighted scores over the number of those claims, not over their
/// weight: divided by the weight, a record of trivial claims only would get its full scores back.
/// </para>
/// <para>
/// Claims that come out together are one observation: theses that share a claim comparable with one of the other, and
/// theses joined through a third in that way, all count as one. So the same bet in thirty theses is one observation. The
/// variance is the larger of two estimates: the spread seen between observations, and the spread the stated
/// probabilities imply. The second keeps a run of confident claims that all came right from looking certain. It takes the
/// larger of what the agent's own probability and what the others' imply, because the score moves with both: a claim at
/// 50% earns the same itself whatever happens, but its peer score still depends on the outcome.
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
        double[] deviations = [.. ordered.Select(c => ImpliedDeviation(c.Probability))];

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
                    deviationSums[owners[j]] += deviations[j];
                }
            }

            double[] ownerMeans = [.. met.Select(o => sums[o] / counts[o])];
            scored.Add(ownerMeans.Length == 0
                ? new ScoredClaim(claim, null, 0)
                : new ScoredClaim(claim, RelativeScores.Peer(logScores[i], ownerMeans), Math.Max(deviations[i], met.Average(o => deviationSums[o] / counts[o]))));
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
            agent.Key, groups.Count < 2 ? null : Interval(compared, groups), agent.Count(), compared.Count, compared.Sum(s => (long)s.Claim.Weight), groups.Count);
    }

    private static ScoreInterval Interval(List<ScoredClaim> claims, List<ScoredClaim[]> groups)
    {
        double mean = claims.Sum(Earned) / claims.Count;
        double observed = groups.Sum(g => Square(g.Sum(s => Earned(s) - mean))) * groups.Count / (groups.Count - 1);
        double implied = groups.Sum(g => Square(g.Sum(s => Share(s.Claim) * s.Deviation)));
        double margin = StudentT.Quantile95(groups.Count - 1) * Math.Sqrt(Math.Max(observed, implied)) / claims.Count;
        return new ScoreInterval(mean, mean - margin, mean + margin);
    }

    private static double Earned(ScoredClaim scored) => Share(scored.Claim) * scored.Score!.Value;

    private static double Share(PeerClaim claim) => claim.Weight / (double)ClaimContribution.FullWeight;

    private static TimeSpan Length(ClaimWindow window) => window.End > window.Start ? window.End - window.Start : TimeSpan.Zero;

    private static bool MadeTogether(ClaimWindow a, ClaimWindow b)
    {
        TimeSpan longer = Length(a) > Length(b) ? Length(a) : Length(b);
        return (a.Start - b.Start).Duration().Ticks <= longer.Ticks / StartShare;
    }

    // The standard deviation of a claim's score if it comes true as often as stated: its two possible log scores,
    // ln p and ln(1 - p), are that far apart. The probability is clamped as the log score clamps it.
    private static double ImpliedDeviation(Probability probability)
    {
        double supported = ClaimScores.Log(probability, true);
        double rejected = ClaimScores.Log(probability, false);
        return Scale * Math.Abs(supported - rejected) * Math.Sqrt(Math.Exp(supported + rejected));
    }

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
