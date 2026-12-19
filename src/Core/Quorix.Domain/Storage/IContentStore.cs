// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Critiques and retrospectives: immutable content with one row per node.</summary>
public interface IContentStore
{
    /// <summary>Writes a critique. Idempotent by ID and <paramref name="hash"/>; never overwrites.</summary>
    Task<WriteOutcome> PublishCritiqueAsync(Critique critique, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>Writes a retrospective. Idempotent by ID and <paramref name="hash"/>; never overwrites.</summary>
    Task<WriteOutcome> PublishRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>
    /// Reserves the one retrospective of a thesis version (<see cref="Retrospective.Thesis"/>), insert-if-absent,
    /// before it is published, so of two concurrent filings exactly one wins. Returns the reserved
    /// retrospective: <paramref name="retrospective"/>, or the one reserved earlier. Does not publish it.
    /// </summary>
    Task<Retrospective> ReserveRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>Reads a critique, or null.</summary>
    Task<Critique?> GetCritiqueAsync(QxId critiqueId, CancellationToken cancellationToken);

    /// <summary>Reads a retrospective, or null.</summary>
    Task<Retrospective?> GetRetrospectiveAsync(QxId retrospectiveId, CancellationToken cancellationToken);

    /// <summary>
    /// Critiques of a target, oldest first, each with when its listing entry was first written (see
    /// <see cref="Listed{T}"/>; republishing a listed critique keeps that time).
    /// </summary>
    Task<Page<Listed<Critique>>> ListCritiquesAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>Retrospectives of any version of a thesis, oldest first.</summary>
    Task<Page<Retrospective>> ListRetrospectivesAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Writes whatever publishing <paramref name="retrospective"/> records about its version's review that is missing:
    /// the entry in the agent's review index (<see cref="IThesisStore.ListReviewedSinceAsync"/>) dated at the
    /// retrospective's own publication time, the reviewed marker, and the removal of the version's obligation. For
    /// retrospectives published before the review index existed; idempotent, and an entry already written is kept.
    /// </summary>
    Task RepairReviewAsync(Retrospective retrospective, CancellationToken cancellationToken);
}
