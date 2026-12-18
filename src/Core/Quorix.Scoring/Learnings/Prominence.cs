// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Learnings;

/// <summary>
/// How prominently a learning appears in a context, in [0, 1]. Status sets the base (adopted 1.0,
/// contested 0.65, hypothesis 0.4, untested 0.2, retired 0.05); relevance votes nudge it by less than
/// ±0.2, and only while evidence is thin (untested or hypothesis), so a fully voted-up hypothesis stays
/// below a contested learning and far below an adopted one. Votes never change status.
/// </summary>
public static class Prominence
{
    /// <summary>The most votes can move prominence up or down.</summary>
    public const double MaxVoteAdjustment = 0.2;

    private const double VoteSaturation = 3.0;

    /// <summary>
    /// Computes prominence. Only the latest vote per <see cref="RelevanceVote.Key"/> counts (a new vote
    /// replaces the old); <c>applies</c> counts +1, <c>does_not_apply</c> and <c>contradicted</c> -1, each times its weight.
    /// </summary>
    public static double Compute(LearningStatus status, IEnumerable<CastVote> votes)
    {
        ArgumentNullException.ThrowIfNull(votes);
        double baseline = status switch
        {
            LearningStatus.Adopted => 1.0,
            LearningStatus.Contested => 0.65,
            LearningStatus.Hypothesis => 0.4,
            LearningStatus.Untested => 0.2,
            LearningStatus.Retired => 0.05,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown learning status."),
        };

        if (status is not (LearningStatus.Untested or LearningStatus.Hypothesis))
        {
            return baseline;
        }

        double net = Current(votes).Sum(v => v.Weight * (v.Vote.Kind == RelevanceVoteKind.Applies ? 1 : -1));
        return Math.Clamp(baseline + (MaxVoteAdjustment * Math.Tanh(net / VoteSaturation)), 0, 1);
    }

    /// <summary>
    /// The latest vote per agent, target and context. Votes cast at the same instant are ordered by vote
    /// ID (the larger wins), so the result does not depend on input order.
    /// </summary>
    public static IEnumerable<CastVote> Current(IEnumerable<CastVote> votes)
    {
        ArgumentNullException.ThrowIfNull(votes);
        return votes
            .GroupBy(v => v.Vote.Key)
            .Select(g => g.OrderByDescending(v => v.Vote.CastAt).ThenByDescending(v => v.Vote.Id).First());
    }
}
