// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>
/// What an attester observed, parsed into the claim metric's canonical encoding. Exactly one of
/// <paramref name="Value"/> (metric claims) and <paramref name="Occurred"/> (event claims) is set.
/// </summary>
/// <param name="Stance">Whether the observation confirms or disputes the claim.</param>
/// <param name="Value">The observed metric value, in micro-units.</param>
/// <param name="Occurred">Whether the event happened.</param>
/// <param name="ObservedAt">When the value held.</param>
/// <param name="Unit">The unit the attester named, for example a currency code; agent text.</param>
/// <param name="Range">Interval evidence; set for <c>touch</c> claims only.</param>
/// <param name="SourceKind">The kind of source read.</param>
/// <param name="SourceRef">The attester's own reference to it; agent text, shown only in an untrusted envelope.</param>
/// <param name="RetrievedAt">When the attester read the source.</param>
public sealed record AttestedReport(
    AttestationStance Stance,
    MetricValue? Value,
    bool? Occurred,
    DateTimeOffset ObservedAt,
    string? Unit,
    AttestedRange? Range,
    AttestationSourceKind SourceKind,
    string SourceRef,
    DateTimeOffset RetrievedAt)
{
    /// <summary>Longest source reference, in characters (A1 section 4.2).</summary>
    public const int SourceRefMaxLength = 200;

    /// <summary>True when the stance and the source kind are known, there is a source reference, and exactly one of <see cref="Value"/> and <see cref="Occurred"/> is set.</summary>
    public bool IsConsistent =>
        Enum.IsDefined(Stance) && Enum.IsDefined(SourceKind) && SourceRef is not null && Value is null != Occurred is null;
}
