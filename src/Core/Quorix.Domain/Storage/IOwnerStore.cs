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
}
