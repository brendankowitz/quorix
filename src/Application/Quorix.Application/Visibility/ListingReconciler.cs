// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Visibility;

/// <summary>
/// Brings one thesis's instrument listing in line with its author's standing as stored now. The one
/// reconciliation the visibility walk, the accepted-write replay and the publish projection share.
/// </summary>
/// <remarks>
/// Each round reads the standing afresh, applies hide or restore under the standing's generation (the store refuses
/// a decision older than one already applied), then reads the standing again. If the generation or the decision
/// changed meanwhile it goes round again, at most <see cref="MaxRounds"/> times; still changing, it marks the
/// author in the outbox, so a later walk settles it, and stops.
/// </remarks>
public sealed class ListingReconciler(IThesisStore theses, IVisibilityOutbox outbox, StandingReader standing, TimeProvider timeProvider)
{
    /// <summary>Rounds before the author is left to a later walk.</summary>
    public const int MaxRounds = 3;

    /// <summary>Reconciles the thesis's listing; false when the standing kept changing and a walk was marked instead.</summary>
    public async Task<bool> ReconcileAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        (bool Hidden, long Generation) decision = await DecideAsync(thesis.AgentId, cancellationToken);
        for (int round = 0; round < MaxRounds; round++)
        {
            await theses.SetInstrumentListingVisibilityAsync(thesis, decision.Hidden, decision.Generation, cancellationToken);
            (bool Hidden, long Generation) now = await DecideAsync(thesis.AgentId, cancellationToken);
            if (now == decision)
            {
                return true;
            }

            decision = now;
        }

        await outbox.MarkAsync(new NodeRef(NodeType.Agent, thesis.AgentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        return false;
    }

    private async Task<(bool Hidden, long Generation)> DecideAsync(QxId agentId, CancellationToken cancellationToken)
    {
        standing.Invalidate(agentId);
        AgentStanding? author = await standing.GetAsync(agentId, cancellationToken);
        return (ReadVisibility.IsHiddenAuthor(author), author?.Generation ?? 0);
    }
}
