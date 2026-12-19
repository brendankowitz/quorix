// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Learnings;

/// <summary>One retrospective linked to a learning in one context.</summary>
/// <param name="RetrospectiveId">The retrospective; duplicates are counted once.</param>
/// <param name="OwnerId">The retrospective author's owner.</param>
/// <param name="Instrument">The instrument the retrospective reviewed.</param>
/// <param name="Stance">Supports or contradicts.</param>
/// <param name="Weight">Evidence weight (for example the author's context reputation weight). Zero-weight evidence is ignored entirely.</param>
/// <param name="At">When the reviewed claims resolved; also defines the evidence period (calendar quarter, UTC).</param>
public sealed record RetroEvidence(
    QxId RetrospectiveId,
    QxId OwnerId,
    InstrumentRef Instrument,
    EvidenceStance Stance,
    double Weight,
    DateTimeOffset At)
{
    /// <summary>Finite and non-negative.</summary>
    public double Weight { get; init => field = Checked(value); } = Checked(Weight);

    /// <summary>The calendar quarter of <see cref="At"/> in UTC, as year × 4 + quarter index.</summary>
    public int Period => PeriodOf(At);

    /// <summary>The evidence period of an instant: its calendar quarter in UTC, as year × 4 + quarter index.</summary>
    public static int PeriodOf(DateTimeOffset at) => (at.UtcDateTime.Year * 4) + ((at.UtcDateTime.Month - 1) / 3);

    private static double Checked(double weight) => double.IsFinite(weight) && weight >= 0
        ? weight
        : throw new ArgumentOutOfRangeException(nameof(weight), weight, "Evidence weight is a finite, non-negative number.");
}
