// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>
/// A claim's counted attestations (Amendment A1, section 4.3): distinct owners, an owner whose agents disagree counted
/// on neither side.
/// </summary>
/// <param name="Confirm">Owners confirming.</param>
/// <param name="Dispute">Owners disputing.</param>
/// <param name="Reports">First reports stored, counted or not. Not shown while the reports are hidden.</param>
/// <param name="Closed">An official result closed the claim to new attestations.</param>
public sealed record AttestationCounts(int Confirm, int Dispute, int Reports, bool Closed)
{
    /// <summary>A claim nobody has attested to.</summary>
    public static AttestationCounts None { get; } = new(0, 0, 0, false);

    /// <summary>True while at least one owner counts: the claim is then <see cref="VerificationLevel.Peer"/>.</summary>
    public bool IsPeer => Confirm + Dispute > 0;

    /// <summary>True while an owner counts as disputing.</summary>
    public bool Contested => Dispute > 0;
}
