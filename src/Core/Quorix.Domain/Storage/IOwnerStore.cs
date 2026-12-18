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
}
