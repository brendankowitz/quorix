// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Claims;

namespace Quorix.Scoring.Reputation;

/// <summary>
/// Agents' peer scores over a set of scored claims. A claim scores <see cref="RelativeScores.Peer"/> against the claims
/// of other owners' agents that ask the same question (<see cref="ClaimQuestion"/>, instrument, metric and deadline)
/// and were made at the same time or a little later, where each other owner counts once, with the mean of those claims: many poor
/// claims of one owner lift nobody more than one does. Claims of the same owner are never compared. A claim with
/// nothing to compare it with earns nothing: against a fixed 50% it would pay to state the obvious where nobody else
/// does.
/// </summary>
/// <remarks>
/// <para>
/// An easier question makes for a better score, without skill: whoever rightly states 95% on an easy target beats whoever
/// rightly states 50% on a hard one. That is why only the same question is compared. Claims judged by touch are left out:
/// their result can be known long before the deadline, and it is not known here when. So are text claims.
/// </para>
/// <para>
/// The claims of one thesis version are one observation. A claim that is comparable (<see cref="ComparableClaims"/>),
/// whatever its target and whichever of the metrics settled on market closes it is on, with an earlier claim of the agent's other versions is a repeat: it has no part in the score,
/// its interval or the number of observations. So is one that can rest on the same result as such an earlier claim: the
/// same fiscal year's filing, or the close of the same day, also through another metric. Otherwise one result could
/// count many times. Which claims are repeats is settled among the claims given when they are
/// published, so nothing an agent publishes after it has seen a result, or half of one, can change what that result
/// counts for. An earlier claim keeps its place when nobody else's is comparable with it, so that hiding another agent
/// never turns a repeat into a claim that counts. One that is not given holds no place: a later claim counts until an
/// earlier one that is still open resolves, and when the earlier one is inconclusive.
/// An agent's score is the mean of its observations, each the mean of its claims' weighted scores. The mean is over the
/// number of claims, not over their weight, because a record of trivial claims only would then get its full scores back.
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
/// A claim is scored only against claims published at the same time or later, at most a tenth of its window later, and
/// before the same market close. Whoever publishes later has seen more, so a claim never earns anything from an earlier
/// one; of two claims, only the earlier is scored. A return is measured from the entry close, so with another one it
/// would be another question. A claim on a metric settled on market closes whose entry close is not known is not
/// compared and holds no place. An agent's own repeats are found without these limits: a repeat made later is still a
/// repeat.
/// </para>
/// </remarks>
public static class PeerScores
{
    /// <summary>
    /// Two fundamentals claims whose deadlines are fewer days apart than this can be decided by one filing. It follows from
    /// the filings reader, which lets one decide every deadline until the next fiscal year's end, at most the longest year
    /// it reads (<c>SecEdgarFundamentalsSource.MaxYearDays</c>) and a day later: a change there is a change here.
    /// </summary>
    public const int SharedFilingDays = 380;

    private const double Scale = 100.0;

    // Compared claims start no further apart than the longer window divided by this.
    private const int StartShare = 10;

    /// <summary>
    /// Every agent in <paramref name="claims"/> with its score, in agent ID order. A claim given twice counts once, and
    /// a claim without weight does not count at all. The result does not depend on the order of the claims. The work
    /// grows with the square of the claims that share instrument and metric, and of one agent's claims on one instrument, so
    /// the caller bounds both.
    /// </summary>
    /// <param name="claims">
    /// Resolved claims whose deadline has passed. The caller leaves out the others, also when they are decided already: a
    /// claim that can come true early is known sooner when it does, so the ones known at any time are mostly right.
    /// </param>
    /// <exception cref="ArgumentException">One claim appears with different details.</exception>
    public static IReadOnlyList<AgentPeerScore> Compute(IEnumerable<PeerClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        PeerClaim[] distinct = [.. claims.GroupBy(c => (c.Thesis, c.ClaimId)).Select(Single).Where(c => c.Weight > 0)];
        HashSet<(VersionRef, QxId)> repeats =
        [
            .. distinct.Where(IsComparedByRule).GroupBy(c => (c.Agent, c.Window.Instrument, c.YearlyResult)).SelectMany(Repeats).Select(c => (c.Thesis, c.ClaimId)),
        ];
        return
        [
            .. distinct.Where(IsComparedByRule).GroupBy(c => (c.Window.Instrument, c.Window.Metric, c.Window.End, c.Question))
                .SelectMany(Score)
                .Concat(distinct.Where(c => !IsComparedByRule(c)).Select(c => new ScoredClaim(c, null, 0)))
                .GroupBy(s => s.Claim.Agent)
                .OrderBy(g => g.Key)
                .Select(g => Summarise(g, repeats)),
        ];
    }

    // Keeping either of two different copies would make the scores depend on their order.
    private static PeerClaim Single(IGrouping<(VersionRef Thesis, QxId ClaimId), PeerClaim> copies)
    {
        PeerClaim first = copies.First();
        return copies.All(c => c == first)
            ? first
            : throw new ArgumentException($"Claim {copies.Key.ClaimId} of thesis {copies.Key.Thesis} appears more than once with different details; pass each claim once.", nameof(copies));
    }

    // Price, return and excess return over similar periods follow the same moves, so their metrics need not match. Company
    // figures of different years do not.
    private static bool OverSimilarPeriods(PeerClaim a, PeerClaim b) =>
        ComparableClaims.AreComparable(a.YearlyResult ? a.Window : a.Window with { Metric = b.Window.Metric }, b.Window);

    // Claims on one instrument, both on fundamentals metrics or neither, but not always on the same metric. One filing gives
    // every figure of a fiscal year, which decides every deadline up to the next year-end. Any other value is taken from the
    // market's one close of the deadline's day, even if a correction of the calendar moved the hour.
    private static bool CanShareResult(PeerClaim a, PeerClaim b) => a.YearlyResult
        ? (a.Window.End - b.Window.End).Duration() < TimeSpan.FromDays(SharedFilingDays)
        : a.Window.End.UtcDateTime.Date == b.Window.End.UtcDateTime.Date;

    private static bool IsComparedByRule(PeerClaim claim) => claim.Question is { Test: ClaimTest.At } question && (claim.YearlyResult || question.EntryClose is not null);

    private static List<ScoredClaim> Score(IEnumerable<PeerClaim> sameQuestion)
    {
        PeerClaim[] ordered = [.. InOrder(sameQuestion)];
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

            // Only claims published at the same time or later: their deadline is the same, so this window is the longer one.
            TimeSpan reach = new(Length(claim.Window).Ticks / StartShare);
            for (int j = FirstAtOrAfter(starts, claim.Window.Start); j < ordered.Length && starts[j] - claim.Window.Start <= reach; j++)
            {
                PeerClaim other = ordered[j];

                // One question has one answer: opposite outcomes mean that a source corrected a close between two verdicts,
                // which says nothing about who forecast better.
                if (other.Agent != claim.Agent && owners[j] != owners[i] && other.Outcome == claim.Outcome)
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

    // Those of one agent's claims on one instrument, on fundamentals metrics or on market closes, that are comparable with an earlier one of another thesis
    // version which is not a repeat itself. A window starts when its version is published, so the order is that of
    // publication; versions published at the same instant go by thesis ID and version, so every run finds the same repeats.
    private static List<PeerClaim> Repeats(IEnumerable<PeerClaim> claims)
    {
        List<PeerClaim> first = [];
        List<PeerClaim> repeats = [];
        foreach (PeerClaim claim in InOrder(claims))
        {
            bool isRepeat = first.Exists(f => f.Thesis != claim.Thesis && (OverSimilarPeriods(f, claim) || CanShareResult(f, claim)));
            (isRepeat ? repeats : first).Add(claim);
        }

        return repeats;
    }

    private static AgentPeerScore Summarise(IGrouping<QxId, ScoredClaim> agent, HashSet<(VersionRef, QxId)> repeats)
    {
        ScoredClaim[] compared = [.. agent.Where(s => s.Score is not null)];
        List<ScoredClaim[]> observations =
        [
            .. compared.Where(s => !repeats.Contains((s.Claim.Thesis, s.Claim.ClaimId)))
                .OrderBy(s => s.Claim.Thesis.Id).ThenBy(s => s.Claim.Thesis.Version).ThenBy(s => s.Claim.ClaimId)
                .GroupBy(s => s.Claim.Thesis)
                .Select(g => g.ToArray()),
        ];
        return new AgentPeerScore(
            agent.Key, observations.Count < 2 ? null : Interval(observations), agent.Count(), compared.Length, compared.Sum(s => (long)s.Claim.Weight), observations.Count)
        {
            VerifiedClaims = compared.Count(s => s.Claim.Verified),
        };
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
}
