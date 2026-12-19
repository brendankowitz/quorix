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
/// after the reservation is completed by retrying the same stance. Pairs linked before reservations existed are
/// checked through their evidence decision, or, when none is recorded yet (the learning aggregates rebuild has not
/// reached the learning), through the opposite edge itself; a learning's own <see cref="Learning.DerivedFrom"/>
/// fixes those retrospectives as supporting. The edge and its decision are written under a durable obligation
/// (<see cref="EvidenceLinks"/>), so a crash between them is finished by the scheduled sweep.
/// </remarks>
public sealed class LinkLearningEvidenceHandler(
    ILearningStore learnings,
    NodeReader nodes,
    IContentStore content,
    IEdgeStore edges,
    ILearningEvidenceStore evidence,
    EvidenceLinks links) : IRequestHandler<LinkLearningEvidence, QxResult<LearningContextState>>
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
        // A link recorded before the stance reservation existed has its decision row once the rebuild has reached the
        // learning; until then the opposite edge itself is the record, one point read either way.
        bool derivedFrom = learning.DerivedFrom.Contains(retrospective.Id);
        EvidenceDecision? decided = await evidence.GetDecisionAsync(learning.Id, retrospective.Id, cancellationToken);
        if ((derivedFrom && wanted != EdgeType.DerivedFrom)
            || decided?.Stance == opposite
            || (decided is null && await edges.GetAsync(opposite, from, to, cancellationToken) is not null))
        {
            return Fail(OppositeStance());
        }

        if (await learnings.ReserveEvidenceStanceAsync(learning.Id, retrospective.Id, wanted, cancellationToken) != wanted)
        {
            return Fail(OppositeStance());
        }

        return await links.WriteAsync(learning, retrospective, wanted, cancellationToken);
    }

    private static QxError OppositeStance() =>
        QxError.Conflict("This retrospective is already linked to the learning with the opposite stance; a retrospective counts one way only.");

    private static QxResult<LearningContextState> Fail(QxError error) => QxResult.Failure<LearningContextState>(error);
}
