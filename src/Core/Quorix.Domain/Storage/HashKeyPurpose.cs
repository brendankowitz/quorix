// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What a stored hash key is for (<see cref="IHashKeyStore"/>). Persisted as small integers; never renumber.</summary>
public enum HashKeyPurpose
{
    /// <summary>
    /// The HMAC key of the client-network hash that limits anonymous and unclaimed-agent feedback per network, so the
    /// limit holds across replicas, restarts and deployments without storing an address.
    /// </summary>
    FeedbackNetwork = 1,

    /// <summary>
    /// The HMAC key that places an action inside its week in the enforcement ledger. Action IDs are minted beside public,
    /// time-ordered content IDs, so without a key a reader could work out the order and match a row to an agent.
    /// </summary>
    EnforcementListOrder = 2,
}
