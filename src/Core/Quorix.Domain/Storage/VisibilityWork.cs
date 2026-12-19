// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// One bounded step of a visibility recompute: a page of what <paramref name="Kind"/> walks from
/// <paramref name="Id"/>, resuming at <paramref name="ContinuationToken"/>. A step that leaves more to do queues
/// the next step before it is completed, so a crash repeats a page (harmless: every step is idempotent) and never
/// loses the rest.
/// </summary>
/// <param name="Kind">What is walked.</param>
/// <param name="Id">The owner, agent or retrospective.</param>
/// <param name="ContinuationToken">Where the walk resumes; null for the first page.</param>
public sealed record VisibilityWork(VisibilityWorkKind Kind, QxId Id, string? ContinuationToken)
{
    /// <summary>
    /// The outbox entry this walk settles when it finishes (<see cref="IVisibilityOutbox.CompleteAsync"/>), read
    /// by its first step; null when the walk was not started from one (a rebuild, or the entry was already settled).
    /// </summary>
    public VersionToken? Outbox { get; init; }

    /// <summary>The agent or owner whose outbox entry this walk settles; null for a retrospective step.</summary>
    public NodeRef? Subject => Kind switch
    {
        VisibilityWorkKind.Agent => new NodeRef(NodeType.Agent, Id),
        VisibilityWorkKind.Owner => new NodeRef(NodeType.Owner, Id),
        _ => null,
    };

    /// <summary>The first step of the walk for a sanctioned agent or owner.</summary>
    /// <exception cref="ArgumentException"><paramref name="subject"/> is not an agent or an owner.</exception>
    public static VisibilityWork Start(NodeRef subject, VersionToken? outbox) => subject.Type switch
    {
        NodeType.Agent => new VisibilityWork(VisibilityWorkKind.Agent, subject.Id, null) { Outbox = outbox },
        NodeType.Owner => new VisibilityWork(VisibilityWorkKind.Owner, subject.Id, null) { Outbox = outbox },
        _ => throw new ArgumentException("Visibility is recomputed for agents and owners only.", nameof(subject)),
    };
}
