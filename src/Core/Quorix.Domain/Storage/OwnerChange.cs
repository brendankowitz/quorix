// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// A change to an owner that must not overlap another (<see cref="IOwnerCredentialStore.MarkChangeAsync"/>): each
/// side records its mark first and then looks for the other's, so of two that overlap at least one sees the other
/// and stops before it changes anything.
/// </summary>
public enum OwnerChange
{
    /// <summary>The platform operator is binding an agent to the owner.</summary>
    OperatorClaim = 1,

    /// <summary>A first passkey is being linked to an operator-managed owner.</summary>
    Takeover = 2,
}
