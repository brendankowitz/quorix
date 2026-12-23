// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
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

    /// <summary>The hash the learning was accepted with, or null when it or its hash is absent. Reads only the stored hash.</summary>
    Task<ContentHash?> GetHashAsync(QxId learningId, CancellationToken cancellationToken);

    /// <summary>
    /// One page of every stored learning, in no set order, for the rebuild jobs. A page may be empty while a token is
    /// returned. Storage contract: a filtered scan of the head rows, so a page costs one service call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<QxId>> ListLearningIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>The status in one context with its concurrency token, or null when never evaluated there.</summary>
    Task<Versioned<LearningContextState>?> GetStateAsync(QxId learningId, string contextHash, CancellationToken cancellationToken);

    /// <summary>The status in every context where the learning has been evaluated.</summary>
    Task<Page<LearningContextState>> ListStatesAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the status in one context. With <paramref name="expected"/> null the write is an insert
    /// that fails with <see cref="ConditionalWriteStatus.PreconditionFailed"/> if a state exists; otherwise
    /// it replaces the state only if the stored token equals <paramref name="expected"/>.
    /// </summary>
    Task<ConditionalWriteResult> SaveStateAsync(LearningContextState state, VersionToken? expected, CancellationToken cancellationToken);

    /// <summary>
    /// Fixes the stance with which a retrospective counts as evidence for a learning:
    /// <see cref="EdgeType.DerivedFrom"/> (supports) or <see cref="EdgeType.ContradictedBy"/>. The reservation
    /// is insert-if-absent and keyed on the (learning, retrospective) pair without the stance, so of
    /// concurrent links with opposite stances exactly one is reserved. Reserving the stored stance again is
    /// a no-op.
    /// </summary>
    /// <returns>The stance stored: <paramref name="stance"/> unless an earlier reservation holds the other one.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stance"/> is neither evidence edge type.</exception>
    Task<EdgeType> ReserveEvidenceStanceAsync(QxId learningId, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken);

    /// <summary>
    /// Per-context states of learnings whose context includes <paramref name="tag"/> in
    /// <paramref name="dimension"/>, optionally only those with <paramref name="status"/>, most prominent
    /// first (the ByContext projection). Used by prior art.
    /// </summary>
    Task<Page<LearningContextState>> ListByContextAsync(ContextDimension dimension, string tag, LearningStatus? status, int limit, string? continuationToken, CancellationToken cancellationToken);
}
