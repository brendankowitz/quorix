// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Owners.</summary>
public interface IOwnerStore
{
    /// <summary>Inserts an owner if absent. Returns <see cref="WriteOutcome.AlreadyExists"/> when the same owner is stored and <see cref="WriteOutcome.Conflict"/> when a different one is.</summary>
    Task<WriteOutcome> CreateAsync(Owner owner, CancellationToken cancellationToken);

    /// <summary>Reads an owner with its concurrency token, or null.</summary>
    Task<Versioned<Owner>?> GetAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>Replaces an owner only if the stored token equals <paramref name="expected"/>.</summary>
    Task<ConditionalWriteResult> UpdateAsync(Owner owner, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>
    /// Binds <paramref name="label"/>'s <see cref="OperatorOwnerLabel.Key"/> to <paramref name="ownerId"/> unless the key
    /// is already bound, and returns the owner the key is bound to: <paramref name="ownerId"/> when this call bound
    /// it, otherwise the earlier owner. Storage contract: one row per key, written insert-if-absent, never changed or
    /// deleted; on an insert conflict the stored row decides, so concurrent callers with different candidate IDs all
    /// get the one winner. Binding does not create the <see cref="Owner"/> record; the caller creates it next.
    /// </summary>
    Task<QxId> BindOperatorOwnerAsync(OperatorOwnerLabel label, QxId ownerId, CancellationToken cancellationToken);

    /// <summary>The owner <paramref name="label"/>'s key is bound to, or null when no owner has that name.</summary>
    Task<QxId?> FindOperatorOwnerAsync(OperatorOwnerLabel label, CancellationToken cancellationToken);

    /// <summary>IDs of the owner's agents.</summary>
    Task<Page<QxId>> ListAgentsAsync(QxId ownerId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically gives <paramref name="agentId"/> one of the owner's <paramref name="maxSlots"/> agent slots.
    /// Storage contract: slots are rows in the owner's partition keyed by agent ID, plus one counter row.
    /// Reserving is one entity-group transaction that inserts the agent's row and merges the counter
    /// (incremented) under If-Match, refused when the counter is at <paramref name="maxSlots"/>; a lost
    /// If-Match is re-read and retried. Reserving for an agent that already holds a row is idempotent: it
    /// returns true without consuming a second slot. Returns false when all slots are held by other agents.
    /// Concurrent callers never exceed the limit.
    /// </summary>
    Task<bool> TryReserveAgentSlotAsync(QxId ownerId, QxId agentId, int maxSlots, CancellationToken cancellationToken);

    /// <summary>
    /// Frees the slot <paramref name="agentId"/> holds, if any: one entity-group transaction that deletes the
    /// agent's row and decrements the counter under If-Match. Idempotent: no row, no change.
    /// </summary>
    Task ReleaseAgentSlotAsync(QxId ownerId, QxId agentId, CancellationToken cancellationToken);

    /// <summary>
    /// The agents that hold one of the owner's slots. A claim reserves the slot before it records the owner on the
    /// agent, so this names every agent bound to the owner by a claim, and any whose claim stopped part way, even
    /// when the row <see cref="ListAgentsAsync"/> reads was never written.
    /// </summary>
    Task<IReadOnlyList<QxId>> ListAgentSlotsAsync(QxId ownerId, CancellationToken cancellationToken);
}
