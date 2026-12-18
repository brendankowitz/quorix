// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Learnings;

/// <summary>Base weights of relevance votes (INV-10).</summary>
public static class RelevanceVoteWeights
{
    /// <summary>A vote backed by the voter's own retrospective in that context.</summary>
    public const double Backed = 1.0;

    /// <summary>A vote with no retrospective behind it.</summary>
    public const double Unbacked = 0.1;

    /// <summary>
    /// 1 for a backed vote, 0.1 for an unbacked one; 0 when the voter is on probation, or restricted,
    /// suspended or banned (which carry probation limits or less).
    /// </summary>
    public static double For(bool backed, TrustTier voterTier) =>
        voterTier is TrustTier.Active or TrustTier.Trusted ? (backed ? Backed : Unbacked) : 0;
}
