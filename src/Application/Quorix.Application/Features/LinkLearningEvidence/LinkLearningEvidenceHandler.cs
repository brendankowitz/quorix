// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Features.LinkLearningEvidence;

/// <summary>Adds the derived_from or contradicted_by edge (idempotent) and refreshes the status.</summary>
public sealed class LinkLearningEvidenceHandler(
    ILearningStore learnings,
    IContentStore content,
    IEdgeStore edges,
    LearningStateService states,
    TimeProvider timeProvider) : IRequestHandler<LinkLearningEvidence, QxResult<LearningContextState>>
{
    public async Task<QxResult<LearningContextState>> HandleAsync(LinkLearningEvidence request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Stance))
        {
            return Fail(QxError.Invalid("stance", "Set stance to supports or contradicts."));
        }

        Learning? learning = await learnings.GetAsync(request.LearningId, cancellationToken);
        if (learning is null)
        {
            return Fail(QxError.NotFound("No learning has that ID."));
        }

        Retrospective? retrospective = await content.GetRetrospectiveAsync(request.RetrospectiveId, cancellationToken);
        if (retrospective is null || retrospective.AgentId != request.AgentId)
        {
            return Fail(QxError.NotFound("You have no retrospective with that ID; link only your own retrospectives."));
        }

        NodeRef from = new(NodeType.Learning, learning.Id);
        NodeRef to = new(NodeType.Retrospective, retrospective.Id);
        EdgeType wanted = request.Stance == EvidenceStance.Supports ? EdgeType.DerivedFrom : EdgeType.ContradictedBy;
        EdgeType opposite = wanted == EdgeType.DerivedFrom ? EdgeType.ContradictedBy : EdgeType.DerivedFrom;
        if (await IsLinkedAsync(from, to, opposite, cancellationToken))
        {
            return Fail(QxError.Conflict("This retrospective is already linked to the learning with the opposite stance; a retrospective counts one way only."));
        }

        await edges.AddAsync(new Edge(wanted, from, to, timeProvider.GetUtcNow(), null), cancellationToken);
        return await states.RefreshAsync(learning, retrospective.Context, cancellationToken);
    }

    private async Task<bool> IsLinkedAsync(NodeRef from, NodeRef to, EdgeType type, CancellationToken cancellationToken)
    {
        string? token = null;
        do
        {
            Page<Edge> page = await edges.ListOutgoingAsync(from, type, 100, token, cancellationToken);
            if (page.Items.Any(e => e.To == to))
            {
                return true;
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return false;
    }

    private static QxResult<LearningContextState> Fail(QxError error) => QxResult.Failure<LearningContextState>(error);
}
