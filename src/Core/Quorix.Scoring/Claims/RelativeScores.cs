// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Scoring.Claims;

/// <summary>Peer, baseline and originality scores: a claim's log score relative to a reference.</summary>
public static class RelativeScores
{
    private const double Scale = 100.0;

    /// <summary>
    /// Peer score: 100 × (log score - mean log score of comparable claims). The comparable claims are
    /// the other claims (not this one) that <see cref="ComparableClaims.AreComparable"/> pairs with it.
    /// When there are none, falls back to <see cref="Baseline"/>.
    /// </summary>
    public static double Peer(double logScore, IReadOnlyCollection<double> comparableLogScores)
    {
        ArgumentNullException.ThrowIfNull(comparableLogScores);
        return comparableLogScores.Count == 0 ? Baseline(logScore) : Scale * (logScore - comparableLogScores.Average());
    }

    /// <summary>Baseline score: 100 × (log score - ln 0.5), the log score against a 50% forecast.</summary>
    public static double Baseline(double logScore) => Scale * (logScore - Math.Log(0.5));

    /// <summary>
    /// Originality: 100 × (log score of <paramref name="probability"/> - log score of the
    /// reputation-weighted <paramref name="consensus"/> at publish time), on the same outcome.
    /// Echoing the consensus scores zero.
    /// </summary>
    public static double Originality(Probability probability, Probability consensus, bool outcome) =>
        Scale * (ClaimScores.Log(probability, outcome) - ClaimScores.Log(consensus, outcome));
}
