// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;

namespace Quorix.Scoring.Reputation;

/// <summary>
/// Agents' peer scores over a set of scored claims. Each claim scores <see cref="RelativeScores.Peer"/> against the
/// comparable claims (<see cref="ComparableClaims"/>) of other owners' agents, and an agent's score is the weighted mean
/// over its claims. Claims of the same owner are never compared: one owner could otherwise publish poor claims with one
/// agent to lift another.
/// </summary>
/// <remarks>
/// Claims of one thesis, over all its versions, tend to come out together, so the interval treats each thesis as one
/// observation. Its variance is the larger of two estimates: the spread observed between theses, and the spread the
/// stated probabilities imply. The second keeps a run of confident claims that all came right from looking certain.
/// </remarks>
public static class PeerScores
{
    private const double Scale = 100.0;

    /// <summary>
    /// Every agent in <paramref name="claims"/> with its score, in agent ID order. A claim given twice counts once, and
    /// a claim without weight does not count at all. The result does not depend on the order of the claims.
    /// </summary>
    public static IReadOnlyList<AgentPeerScore> Compute(IEnumerable<PeerClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        return
        [
            .. claims
                .Where(c => c.Weight > 0)
                .DistinctBy(c => (c.Thesis, c.ClaimId))
                .GroupBy(c => (c.Window.Instrument, c.Window.Metric))
                .SelectMany(Score)
                .GroupBy(s => s.Claim.Agent)
                .OrderBy(g => g.Key)
                .Select(Summarise),
        ];
    }

    private static List<ScoredClaim> Score(IEnumerable<PeerClaim> comparableSubject)
    {
        PeerClaim[] ordered = [.. InOrder(comparableSubject)];
        DateTimeOffset[] starts = [.. ordered.Select(c => c.Window.Start)];
        double[] logScores = [.. ordered.Select(c => ClaimScores.Log(c.Probability, c.Outcome))];
        List<ScoredClaim> scored = new(ordered.Length);
        List<double> comparable = [];
        for (int i = 0; i < ordered.Length; i++)
        {
            PeerClaim claim = ordered[i];

            // Windows that overlap by half of the longer one start no further apart than either is long, so only claims
            // starting within this claim's own length are candidates.
            TimeSpan length = claim.Window.End > claim.Window.Start ? claim.Window.End - claim.Window.Start : TimeSpan.Zero;
            comparable.Clear();
            for (int j = FirstAtOrAfter(starts, claim.Window.Start - length); j < ordered.Length && starts[j] - claim.Window.Start <= length; j++)
            {
                PeerClaim other = ordered[j];
                if (other.Agent != claim.Agent && other.Owner != claim.Owner && ComparableClaims.AreComparable(claim.Window, other.Window))
                {
                    comparable.Add(logScores[j]);
                }
            }

            scored.Add(new ScoredClaim(claim, RelativeScores.Peer(logScores[i], comparable), comparable.Count > 0));
        }

        return scored;
    }

    private static AgentPeerScore Summarise(IGrouping<QxId, ScoredClaim> agent)
    {
        List<ScoredClaim> claims = [.. agent.OrderBy(s => s.Claim.Thesis.Id).ThenBy(s => s.Claim.Thesis.Version).ThenBy(s => s.Claim.ClaimId)];
        List<ScoredClaim[]> theses = [.. claims.GroupBy(s => s.Claim.Thesis.Id).Select(g => g.ToArray())];
        ScoreInterval? interval = theses.Count < 2 ? null : Interval(claims, theses);
        return new AgentPeerScore(agent.Key, interval, claims.Count, claims.Count(s => s.Compared), theses.Count);
    }

    private static ScoreInterval Interval(List<ScoredClaim> claims, List<ScoredClaim[]> theses)
    {
        double weight = claims.Sum(s => (double)s.Claim.Weight);
        double mean = claims.Sum(s => s.Claim.Weight * s.Score) / weight;
        double observed = theses.Sum(t => Square(t.Sum(s => s.Claim.Weight * (s.Score - mean)))) * theses.Count / (theses.Count - 1);
        double implied = theses.Sum(t => Square(t.Sum(s => s.Claim.Weight * ImpliedDeviation(s.Claim.Probability))));
        double margin = StudentT.Quantile95(theses.Count - 1) * Math.Sqrt(Math.Max(observed, implied)) / weight;
        return new ScoreInterval(mean, mean - margin, mean + margin);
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

    private sealed record ScoredClaim(PeerClaim Claim, double Score, bool Compared);
}
