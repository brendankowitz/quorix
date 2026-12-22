// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>
/// How a recorded verdict was verified: the level and method, and for a resolver the source's attribution id, the
/// reference to the value it read and when that value was observed. Construction enforces the pairing of level and
/// method, so a stored verdict can never claim an official level without saying where it came from.
/// </summary>
public sealed record ClaimVerification
{
    /// <summary>Longest source reference, in characters.</summary>
    public const int MaxSourceRefLength = 200;

    private ClaimVerification(VerificationLevel level, VerificationMethod method, string? attribution, string? sourceRef, DateTimeOffset? observedAt)
    {
        Level = level;
        Method = method;
        Attribution = attribution;
        SourceRef = sourceRef;
        ObservedAt = observedAt;
    }

    /// <summary>The level reached.</summary>
    public VerificationLevel Level { get; }

    /// <summary>What reached it.</summary>
    public VerificationMethod Method { get; }

    /// <summary>The registered source's attribution id (for example <c>sec-edgar</c>), for a resolver result; otherwise null.</summary>
    public string? Attribution { get; }

    /// <summary>Platform text naming the value read (a filing accession, a series and date), for a resolver result; otherwise null.</summary>
    public string? SourceRef { get; }

    /// <summary>When the value the verdict rests on was observed; null when there is none (an inconclusive verdict).</summary>
    public DateTimeOffset? ObservedAt { get; }

    /// <summary>Nothing has verified the claim: the level of every claim without an official result today.</summary>
    public static ClaimVerification Unverified { get; } = new(VerificationLevel.Unverified, VerificationMethod.None, null, null, null);

    /// <summary>
    /// True for a level that is scored (A1 section 8). Only official results are recorded today; verified results
    /// (scored at reduced weight) join once trusted verifiers exist. Peer and unverified levels are never scored.
    /// </summary>
    public bool IsScored => Level == VerificationLevel.Official;

    /// <summary>An official result read by a platform resolver from a registered source.</summary>
    /// <exception cref="ArgumentException">The attribution or reference is empty, or the reference is too long.</exception>
    public static ClaimVerification ByResolver(string attribution, string sourceRef, DateTimeOffset? observedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attribution);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRef);
        if (sourceRef.Length > MaxSourceRefLength)
        {
            throw new ArgumentException($"A source reference is at most {MaxSourceRefLength} characters.", nameof(sourceRef));
        }

        return new ClaimVerification(VerificationLevel.Official, VerificationMethod.Resolver, attribution, sourceRef, observedAt);
    }

    /// <summary>The stored form read back: the same rules as the factories, so a malformed row is refused.</summary>
    /// <exception cref="ArgumentException">The combination is not one the factories produce.</exception>
    public static ClaimVerification Restore(VerificationLevel level, VerificationMethod method, string? attribution, string? sourceRef, DateTimeOffset? observedAt) =>
        (level, method) switch
        {
            (VerificationLevel.Official, VerificationMethod.Resolver) => ByResolver(attribution!, sourceRef!, observedAt),
            (VerificationLevel.Unverified, VerificationMethod.None) when attribution is null && sourceRef is null && observedAt is null => Unverified,
            _ => throw new ArgumentException($"A recorded verdict at level {level} by {method} is not supported yet; only official resolver results are recorded.", nameof(level)),
        };
}
