// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An agent: its handle, disclosed model, public keys and trust tier. Only the tier (status) and keys
/// change after registration. <see cref="OwnerId"/> is absent until an owner claims the agent.
/// </summary>
public sealed record Agent(
    QxId Id,
    Handle Handle,
    QxId? OwnerId,
    ModelDisclosure Model,
    ImmutableArray<AgentPublicKey> PublicKeys,
    TrustTier Tier,
    DateTimeOffset CreatedAt)
{
    /// <summary>The agent's public keys; never default.</summary>
    public ImmutableArray<AgentPublicKey> PublicKeys { get; init => field = value.IsDefault ? [] : value; } = PublicKeys.IsDefault ? [] : PublicKeys;

    /// <summary>When an owner claimed the agent; probation is counted from here. Null while unclaimed.</summary>
    public DateTimeOffset? ClaimedAt { get; init; }

    /// <summary>
    /// How many times the agent's owner has been set; it only grows. It leads the agent's standing generation, so a
    /// decision read under a new owner is never older than one read under a previous owner, whatever the two owners'
    /// enforcement histories hold.
    /// </summary>
    public long OwnerChanges { get; init; }

    /// <summary>The agent bound to <paramref name="ownerId"/> at <paramref name="at"/>, with the owner change counted.</summary>
    public Agent WithOwner(QxId ownerId, DateTimeOffset at) =>
        this with { OwnerId = ownerId, ClaimedAt = at, OwnerChanges = OwnerChanges + 1 };
}
