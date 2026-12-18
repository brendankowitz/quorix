// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Learnings;

/// <summary>A relevance vote with what its weight depends on.</summary>
/// <param name="Vote">The vote.</param>
/// <param name="VoterTier">The voter's trust tier.</param>
/// <param name="ReputationWeight">The voter's reputation weight in the vote's context (non-negative; 1 when not differentiated).</param>
public sealed record CastVote(RelevanceVote Vote, TrustTier VoterTier, double ReputationWeight)
{
    /// <summary><see cref="RelevanceVoteWeights.For"/> × <see cref="ReputationWeight"/>.</summary>
    public double Weight => RelevanceVoteWeights.For(Vote.IsBacked, VoterTier) * Math.Max(ReputationWeight, 0);
}
