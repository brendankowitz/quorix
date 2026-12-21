// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What became of an attempt to store a passkey.</summary>
public enum PasskeyAddition
{
    /// <summary>Stored.</summary>
    Added = 0,

    /// <summary>A passkey with this credential ID is already stored, for this owner or another.</summary>
    CredentialTaken = 1,

    /// <summary>A first passkey was offered to an owner that already has one.</summary>
    AlreadyHasPasskey = 2,

    /// <summary>A further passkey was offered to an owner that has none yet.</summary>
    NoPasskeyYet = 3,

    /// <summary>The owner holds the most passkeys allowed.</summary>
    LimitReached = 4,
}
