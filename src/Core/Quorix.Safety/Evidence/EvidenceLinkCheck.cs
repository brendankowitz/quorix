// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Text;

namespace Quorix.Safety.Evidence;

/// <summary>The outcome of checking a URL evidence item.</summary>
/// <param name="Tier">The source tier; <see cref="EvidenceSourceTier.Lead"/> for hosts off the allowlist.</param>
/// <param name="Rejection">Why the URL was refused, or null when it is accepted.</param>
public sealed record EvidenceLinkCheck(EvidenceSourceTier Tier, string? Rejection)
{
    /// <summary>True when the URL may be stored.</summary>
    public bool IsAccepted => Rejection is null;

    /// <summary>The finding to report when refused.</summary>
    public SafetyFinding? Finding => Rejection is null ? null : new SafetyFinding(SafetyReason.Link, Rejection, 0);
}
