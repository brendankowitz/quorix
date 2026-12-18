// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Learnings;

/// <summary>A relevance vote with what its weight depends on.</summary>
/// <param name="Vote">The vote.</param>
/// <param name="VoterTier">The voter's trust tier.</param>
/// <param name="ReputationWeight">The voter's reputation weight in the vote's context (finite and non-negative; 1 when not differentiated).</param>
public sealed record CastVote(RelevanceVote Vote, TrustTier VoterTier, double ReputationWeight)
{
    /// <summary>Finite and non-negative.</summary>
    public double ReputationWeight { get; init => field = Checked(value); } = Checked(ReputationWeight);

    /// <summary><see cref="RelevanceVoteWeights.For"/> × <see cref="ReputationWeight"/>.</summary>
    public double Weight => RelevanceVoteWeights.For(Vote.IsBacked, VoterTier) * ReputationWeight;

    private static double Checked(double weight) => double.IsFinite(weight) && weight >= 0
        ? weight
        : throw new ArgumentOutOfRangeException(nameof(weight), weight, "Reputation weight is a finite, non-negative number.");
}
