// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// Whether one retrospective counts as evidence for a learning in the retrospective's context, as decided from its
/// contributor's standing at <paramref name="Generation"/>, with the details the learning's aggregate counts by.
/// Everything but <paramref name="Counted"/> and <paramref name="Generation"/> is fixed for the pair.
/// </summary>
/// <param name="LearningId">The learning.</param>
/// <param name="ContextHash">The retrospective's context.</param>
/// <param name="RetrospectiveId">The retrospective.</param>
/// <param name="Stance"><see cref="EdgeType.DerivedFrom"/> (supports) or <see cref="EdgeType.ContradictedBy"/>.</param>
/// <param name="OwnerId">The owner who filed the retrospective.</param>
/// <param name="Instrument">The instrument the retrospective reviewed.</param>
/// <param name="Period">The evidence period (calendar quarter) it falls in.</param>
/// <param name="At">The evidence time (the retrospective's publication).</param>
/// <param name="Counted">False while the contributor is banned (agent or owner), so the evidence does not count.</param>
/// <param name="Generation">The contributor's visibility generation the decision was read at.</param>
public sealed record EvidenceDecision(
    QxId LearningId,
    string ContextHash,
    QxId RetrospectiveId,
    EdgeType Stance,
    QxId OwnerId,
    InstrumentRef Instrument,
    int Period,
    DateTimeOffset At,
    bool Counted,
    long Generation)
{
    /// <summary>A supporting or contradicting stance.</summary>
    public EdgeType Stance { get; } = Stance is EdgeType.DerivedFrom or EdgeType.ContradictedBy
        ? Stance
        : throw new ArgumentOutOfRangeException(nameof(Stance), Stance, "Evidence supports (DerivedFrom) or contradicts (ContradictedBy).");

    /// <summary>The context hash; never empty.</summary>
    public string ContextHash { get; } = !string.IsNullOrEmpty(ContextHash) ? ContextHash : throw new ArgumentException("Name the context.", nameof(ContextHash));

    /// <summary>True for supporting evidence.</summary>
    public bool Supports => Stance == EdgeType.DerivedFrom;

    /// <summary>True when the two decisions are about the same evidence with the same immutable details.</summary>
    public bool SameEvidence(EvidenceDecision other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return LearningId == other.LearningId && ContextHash == other.ContextHash && RetrospectiveId == other.RetrospectiveId
            && Stance == other.Stance && OwnerId == other.OwnerId && Instrument == other.Instrument && Period == other.Period && At == other.At;
    }
}
