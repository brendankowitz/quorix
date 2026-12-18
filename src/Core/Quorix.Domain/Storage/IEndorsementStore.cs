// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Endorsements: one per agent per target.</summary>
public interface IEndorsementStore
{
    /// <summary>Insert-if-absent on (target, agent). Returns false when the agent already endorsed the target (nothing changed).</summary>
    Task<bool> TryAddAsync(Endorsement endorsement, CancellationToken cancellationToken);

    /// <summary>The agent's endorsement of the target with its concurrency token, or null.</summary>
    Task<Versioned<Endorsement>?> GetAsync(NodeRef target, QxId agentId, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces an endorsement (for example its strength) only if the stored token equals
    /// <paramref name="expected"/>; <see cref="ConditionalWriteStatus.NotFound"/> when there is none.
    /// </summary>
    Task<ConditionalWriteResult> UpdateAsync(Endorsement endorsement, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>All endorsements of a target, including expired ones (callers filter with <see cref="Endorsement.IsActiveAt"/>).</summary>
    Task<Page<Endorsement>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken);
}
