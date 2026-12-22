// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// One bounded step of a visibility walk for <paramref name="Mark"/>, resuming at
/// <paramref name="ContinuationToken"/>. What it walks follows from the mark's subject: an owner's agents, an
/// agent's theses and then its attestations, a thesis's retrospectives, the learnings a retrospective is evidence for,
/// or the attestations to score on a claim that became official. A step queues its
/// continuation before it is completed, and gives each child it fans out to an obligation of its own before
/// queueing it; the last step settles the mark. A crash repeats a step (every step is idempotent) and a lost or
/// poisoned message leaves the mark for the outbox sweep.
/// </summary>
/// <param name="Mark">The obligation this walk settles.</param>
/// <param name="Confirmed">The cause is recorded and its effects are finished; false only for a walk the
/// enforcement path or the sweep has not yet checked.</param>
/// <param name="ContinuationToken">Where the walk resumes; null for the first page.</param>
public sealed record VisibilityWork(VisibilityMark Mark, bool Confirmed, string? ContinuationToken)
{
    /// <summary>The node types a walk can start from.</summary>
    public static bool IsWalkable(NodeType type) => type is NodeType.Owner or NodeType.Agent or NodeType.Thesis or NodeType.Retrospective or NodeType.Claim;
}
