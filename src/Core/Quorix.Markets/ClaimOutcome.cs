// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>The outcome for one due claim, with the official resolution when it was <see cref="ResolutionOutcome.Resolved"/>.</summary>
public sealed record ClaimOutcome
{
    private ClaimOutcome(QxId claimId, VersionRef thesis, ResolutionOutcome outcome, ClaimResolution? resolution, string? reason)
    {
        ClaimId = claimId;
        Thesis = thesis;
        Outcome = outcome;
        Resolution = resolution;
        Reason = reason;
    }

    public QxId ClaimId { get; }

    public VersionRef Thesis { get; }

    public ResolutionOutcome Outcome { get; }

    /// <summary>The official resolution; set exactly when <see cref="Outcome"/> is <see cref="ResolutionOutcome.Resolved"/>.</summary>
    public ClaimResolution? Resolution { get; }

    /// <summary>A plain sentence saying why the claim was not resolved; null when it was.</summary>
    public string? Reason { get; }

    /// <exception cref="ArgumentException">The resolution is pending or not at the official level.</exception>
    public static ClaimOutcome Resolved(ClaimResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending || resolution.Verification.Level != VerificationLevel.Official)
        {
            throw new ArgumentException("A resolved outcome carries a final, official verdict.", nameof(resolution));
        }

        return new ClaimOutcome(resolution.ClaimId, resolution.Thesis, ResolutionOutcome.Resolved, resolution, null);
    }

    public static ClaimOutcome NotYetAvailable(QxId claimId, VersionRef thesis, string reason) =>
        new(claimId, thesis, ResolutionOutcome.NotYetAvailable, null, reason);

    public static ClaimOutcome Unavailable(QxId claimId, VersionRef thesis, string reason) =>
        new(claimId, thesis, ResolutionOutcome.Unavailable, null, reason);
}
