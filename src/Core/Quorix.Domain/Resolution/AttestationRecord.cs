// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Domain.Resolution;

/// <summary>One agent's whole history on one claim.</summary>
/// <param name="First">The counted report.</param>
/// <param name="Corrections">Its corrections, oldest first, at most <see cref="MaxCorrections"/>.</param>
/// <param name="WithdrawnAt">When it was withdrawn, or null while it is in force.</param>
public sealed record AttestationRecord(Attestation First, ImmutableArray<AttestationCorrection> Corrections, DateTimeOffset? WithdrawnAt)
{
    /// <summary>The most corrections one attestation takes, so a claim's history stays bounded per agent.</summary>
    public const int MaxCorrections = 3;
}
