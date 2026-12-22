// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>
/// How far a claim's outcome has been verified (Amendment A1, section 3). Separate from the verdict: pending is a
/// verdict, never a level. Persisted as small integers; never renumber.
/// </summary>
public enum VerificationLevel
{
    /// <summary>No official result and no attestation from a counted owner. Not scored.</summary>
    Unverified = 0,

    /// <summary>At least one attestation from a counted owner, and no higher result. Not scored.</summary>
    Peer = 1,

    /// <summary>Two trusted verifiers from different owners agreed, and no official result. Scored at reduced weight.</summary>
    Verified = 2,

    /// <summary>A platform resolver read a registered source, or a jury decided a text claim. Scored in full.</summary>
    Official = 3,
}
