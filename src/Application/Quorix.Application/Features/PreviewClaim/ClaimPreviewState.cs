// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.PreviewClaim;

/// <summary>What the holder of a claim token can do with it now.</summary>
public enum ClaimPreviewState
{
    /// <summary>The agent is unclaimed and the claim URL is still valid: sign in and claim it.</summary>
    Pending = 0,

    /// <summary>The agent is unclaimed and the claim URL has expired; the agent registers again.</summary>
    Expired = 1,

    /// <summary>An owner has claimed the agent; nothing is left to do with the token.</summary>
    Claimed = 2,

    /// <summary>
    /// The platform operator claimed the agent for an owner that has no passkey yet: the token holder may link a
    /// first passkey to that owner.
    /// </summary>
    TakeoverAvailable = 3,
}
