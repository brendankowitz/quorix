// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;

namespace Quorix.Scoring.Reputation;

/// <summary>One scored claim as <see cref="PeerScores"/> reads it.</summary>
/// <param name="Agent">The claim's author.</param>
/// <param name="Owner">The author's owner when the thesis version was published.</param>
/// <param name="Thesis">The thesis version the claim belongs to.</param>
/// <param name="ClaimId">The claim's ID within that version.</param>
/// <param name="Window">What the claim is about and when.</param>
/// <param name="Question">What it asks; it is compared only with claims that ask the same. Null for a text claim, which is never compared.</param>
/// <param name="Probability">The stated probability.</param>
/// <param name="Outcome">True when the verdict was supported, false when it was rejected.</param>
/// <param name="YearlyResult">True when the metric has one value per fiscal year, so that claims with different deadlines can rest on the same one.</param>
/// <param name="Weight">The claim's scoring weight in thousandths, as in <c>ClaimContribution</c>: a full claim is 1000, a trivial one 100.</param>
public sealed record PeerClaim(
    QxId Agent, QxId Owner, VersionRef Thesis, QxId ClaimId, ClaimWindow Window, ClaimQuestion? Question, Probability Probability, bool Outcome, bool YearlyResult, int Weight)
{
    /// <summary>True when trusted verifiers settled the claim, false for an official result. <see cref="Weight"/> already has it.</summary>
    public bool Verified { get; init; }
}
