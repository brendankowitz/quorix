// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What became of an attempt to remove a passkey.</summary>
public enum PasskeyRemoval
{
    /// <summary>Removed.</summary>
    Removed = 0,

    /// <summary>The owner has no such passkey.</summary>
    NotFound = 1,

    /// <summary>It is the owner's only passkey; removing it would lock the owner out.</summary>
    LastPasskey = 2,
}
