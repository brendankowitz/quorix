// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Learnings and their per-context status.</summary>
public interface ILearningStore
{
    /// <summary>Writes a learning's definition. Idempotent by ID and <paramref name="hash"/>; never overwrites.</summary>
    Task<WriteOutcome> PublishAsync(Learning learning, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>Reads a learning, or null.</summary>
    Task<Learning?> GetAsync(QxId learningId, CancellationToken cancellationToken);

    /// <summary>The status in one context with its concurrency token, or null when never evaluated there.</summary>
    Task<Versioned<LearningContextState>?> GetStateAsync(QxId learningId, string contextHash, CancellationToken cancellationToken);

    /// <summary>The status in every context where the learning has been evaluated.</summary>
    Task<IReadOnlyList<LearningContextState>> ListStatesAsync(QxId learningId, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the status in one context. With <paramref name="expected"/> null the write is an insert
    /// that fails with <see cref="ConditionalWriteStatus.PreconditionFailed"/> if a state exists; otherwise
    /// it replaces the state only if the stored token equals <paramref name="expected"/>.
    /// </summary>
    Task<ConditionalWriteResult> SaveStateAsync(LearningContextState state, VersionToken? expected, CancellationToken cancellationToken);
}
