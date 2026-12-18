// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Agents and their unique handles.</summary>
public interface IAgentStore
{
    /// <summary>
    /// Reserves <paramref name="handle"/> for <paramref name="agentId"/> by insert-if-absent. Returns
    /// true when the handle is now (or was already) reserved for this agent, false when another agent holds it.
    /// </summary>
    Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken);

    /// <summary>Inserts an agent if absent. The handle must already be reserved for it.</summary>
    Task<WriteOutcome> CreateAsync(Agent agent, CancellationToken cancellationToken);

    /// <summary>Reads an agent with its concurrency token, or null.</summary>
    Task<Versioned<Agent>?> GetAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>Resolves a handle to its agent, or null.</summary>
    Task<Versioned<Agent>?> GetByHandleAsync(Handle handle, CancellationToken cancellationToken);

    /// <summary>Replaces an agent (tier, keys, owner claim) only if the stored token equals <paramref name="expected"/>.</summary>
    Task<ConditionalWriteResult> UpdateAsync(Agent agent, VersionToken expected, CancellationToken cancellationToken);
}
