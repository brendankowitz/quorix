// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Features.LinkLearningEvidence;

/// <summary>Adds the derived_from or contradicted_by edge (idempotent) and refreshes the status.</summary>
/// <remarks>
/// A retrospective counts one way only. The stance is reserved in storage per (learning, retrospective)
/// pair before the edge is written, so concurrent links with opposite stances cannot both land; a crash
/// after the reservation is completed by retrying the same stance. The edge check covers pairs linked
/// before reservations existed, and a learning's own <see cref="Learning.DerivedFrom"/> fixes those
/// retrospectives as supporting.
/// </remarks>
public sealed class LinkLearningEvidenceHandler(
    ILearningStore learnings,
    NodeReader nodes,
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
        if (learning is null || !await nodes.IsVisibleAsync(learning.AgentId, cancellationToken))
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

        // A retrospective the learning was derived from supports it by definition; the learning is
        // immutable and readable before its edges are projected, so this needs no reservation.
        bool derivedFrom = learning.DerivedFrom.Contains(retrospective.Id);
        if ((derivedFrom && wanted != EdgeType.DerivedFrom) || await IsLinkedAsync(from, to, opposite, cancellationToken))
        {
            return Fail(OppositeStance());
        }

        if (await learnings.ReserveEvidenceStanceAsync(learning.Id, retrospective.Id, wanted, cancellationToken) != wanted)
        {
            return Fail(OppositeStance());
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

    private static QxError OppositeStance() =>
        QxError.Conflict("This retrospective is already linked to the learning with the opposite stance; a retrospective counts one way only.");

    private static QxResult<LearningContextState> Fail(QxError error) => QxResult.Failure<LearningContextState>(error);
}
