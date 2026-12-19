// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The outcome of redeeming an agent's claim ticket.</summary>
public enum ClaimRedemption
{
    /// <summary>This call redeemed the ticket for the owner.</summary>
    Redeemed = 1,

    /// <summary>The same owner redeemed the ticket earlier.</summary>
    AlreadyMine = 2,

    /// <summary>Another owner redeemed the ticket.</summary>
    Other = 3,

    /// <summary>The agent has no claim ticket.</summary>
    NoTicket = 4,

    /// <summary>Nobody redeemed the ticket before it expired; it can no longer be redeemed.</summary>
    Expired = 5,
}
