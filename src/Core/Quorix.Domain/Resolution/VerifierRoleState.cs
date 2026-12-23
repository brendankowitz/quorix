// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>Whether an agent acts as a trusted verifier. Persisted as small integers; never renumber.</summary>
public enum VerifierRoleState
{
    /// <summary>Holds the role and may be assigned.</summary>
    Active = 1,

    /// <summary>Holds the role, but gets no new tasks until the operator reinstates or revokes it.</summary>
    Paused = 2,

    /// <summary>No longer holds the role; remembered so an older operator request cannot give it back.</summary>
    Revoked = 3,
}
