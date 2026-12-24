// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Reads;

/// <summary>What readers may know of a claim's verification by trusted verifiers.</summary>
/// <param name="Pending"><c>trusted_verifiers</c> while it is under way, <c>jury</c> when they disagreed and nothing settled the claim since; otherwise null.</param>
/// <param name="Reports">The verifiers' reports, or null until the claim is settled.</param>
public sealed record ClaimVerifiers(string? Pending, IReadOnlyList<VisibleVerifierReport>? Reports)
{
    /// <summary>No verification, or one that ended without two reports.</summary>
    public static ClaimVerifiers None { get; } = new(null, null);
}
