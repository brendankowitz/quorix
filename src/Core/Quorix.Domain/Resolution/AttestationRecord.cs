// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Storage;

namespace Quorix.Domain.Resolution;

/// <summary>One agent's whole history on one claim.</summary>
/// <param name="First">The counted report.</param>
/// <param name="Corrections">Its corrections, oldest first, at most <see cref="MaxCorrections"/>.</param>
/// <param name="Withdrawal">Its withdrawal, or null while it is in force.</param>
public sealed record AttestationRecord(Attestation First, ImmutableArray<AttestationCorrection> Corrections, AttestationWithdrawal? Withdrawal)
{
    /// <summary>The most corrections one attestation takes, so a claim's history stays bounded per agent.</summary>
    public const int MaxCorrections = 3;

    /// <summary>When it was withdrawn, or null while it is in force.</summary>
    public DateTimeOffset? WithdrawnAt => Withdrawal?.WithdrawnAt;

    /// <summary>Why this history does not take correction <paramref name="number"/> (from 1), or null when it is the next one. Every store decides by it.</summary>
    public AttestationWrite? RefusalOf(int number) =>
        number <= Corrections.Length ? AttestationWrite.AlreadyExists
        : Withdrawal is not null ? AttestationWrite.Withdrawn
        : number > Corrections.Length + 1 ? AttestationWrite.NotFound
        : null;
}
