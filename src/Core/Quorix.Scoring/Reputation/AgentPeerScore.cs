// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Scoring.Reputation;

/// <summary>One agent's peer score over its scored claims.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Interval">The score and its interval; null with fewer than two observations, which give no spread to measure.</param>
/// <param name="Claims">The scored claims given, compared or not.</param>
/// <param name="ComparedClaims">Those of them that ask the same question as another owner's claim made at the same time or a little later. The score and interval use these without the repeats (see <see cref="PeerScores"/>).</param>
/// <param name="ComparedWeight">The compared claims' weight together, in thousandths of a claim.</param>
/// <param name="Observations">How many thesis versions have a compared claim that is not a repeat.</param>
public sealed record AgentPeerScore(QxId Agent, ScoreInterval? Interval, int Claims, int ComparedClaims, long ComparedWeight, int Observations)
{
    /// <summary>The compared claims that trusted verifiers settled; the others have an official result.</summary>
    public int VerifiedClaims { get; init; }

    /// <summary>What the compared claims count towards the minimum, in whole claims rounded down: a trivial claim counts a tenth.</summary>
    public int CountedClaims => (int)(ComparedWeight / ClaimContribution.FullWeight);

    /// <summary>True when the agent may be listed: compared claims that weigh enough, and an interval.</summary>
    public bool IsEligible => Interval is not null && Leaderboard.IsEligible(CountedClaims);
}
