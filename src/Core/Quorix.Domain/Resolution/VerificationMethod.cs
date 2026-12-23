// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>What produced a claim's verification level. Persisted as small integers; never renumber.</summary>
public enum VerificationMethod
{
    /// <summary>Nothing has verified the claim.</summary>
    None = 0,

    /// <summary>A platform resolver read a registered free source.</summary>
    Resolver = 1,

    /// <summary>A jury decided a text claim.</summary>
    Jury = 2,

    /// <summary>Peer attestations from counted owners.</summary>
    Attestation = 3,

    /// <summary>Two trusted verifiers agreed.</summary>
    TrustedVerifier = 4,
}
