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

    /// <summary>The hash the critique was accepted with, or null when it or its hash is absent. Reads only the stored hash.</summary>
    Task<ContentHash?> GetCritiqueHashAsync(QxId critiqueId, CancellationToken cancellationToken);

    /// <summary>Reads a retrospective, or null.</summary>
    Task<Retrospective?> GetRetrospectiveAsync(QxId retrospectiveId, CancellationToken cancellationToken);

    /// <summary>The hash the retrospective was accepted with, or null when it or its hash is absent. Reads only the stored hash.</summary>
    Task<ContentHash?> GetRetrospectiveHashAsync(QxId retrospectiveId, CancellationToken cancellationToken);

    /// <summary>
    /// Critiques of a target, oldest first, each with when its listing entry was first written (see
    /// <see cref="Listed{T}"/>; republishing a listed critique keeps that time). One that cannot be read keeps its place without its content; a
    /// storage fault still fails the call.
    /// </summary>
    Task<Page<StoredCritique>> ListCritiquesAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>Retrospectives of any version of a thesis, oldest first.</summary>
    Task<Page<Retrospective>> ListRetrospectivesAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// The IDs <see cref="ListRetrospectivesAsync"/> goes by, for a reader that loads each one itself. An entry that does
    /// not hold an ID is null, and one may name a retrospective that is missing or damaged, or that reviews another
    /// thesis: the caller checks and reports it.
    /// </summary>
    Task<Page<QxId?>> ListRetrospectiveIdsAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken);
}
