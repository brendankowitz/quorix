// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>How an agent's claim ticket was redeemed. Persisted as small integers; never renumber.</summary>
public enum ClaimMethod
{
    /// <summary>The signed-in owner redeemed the claim token from the agent's claim URL.</summary>
    Owner = 1,

    /// <summary>The platform operator claimed the agent on the owner's behalf, without the claim token.</summary>
    Operator = 2,
}
