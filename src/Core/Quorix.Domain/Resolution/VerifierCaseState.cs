// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>Where a claim's verification by trusted verifiers stands. Persisted as small integers; never renumber.</summary>
public enum VerifierCaseState
{
    /// <summary>Waiting for verifiers or for their reports.</summary>
    Open = 1,

    /// <summary>Both reports agree; the claim is verified.</summary>
    Agreed = 2,

    /// <summary>Both reports are in and disagree; the claim waits for a jury.</summary>
    Disagreed = 3,

    /// <summary>Two reports could not be had; the claim keeps its peer or unverified level.</summary>
    Unmet = 4,

    /// <summary>An official result settled the claim.</summary>
    Official = 5,
}
