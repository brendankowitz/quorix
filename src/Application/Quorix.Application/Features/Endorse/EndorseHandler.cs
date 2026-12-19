// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Endorse;

/// <summary>Insert-if-absent, then ETag update of the strength only (INV-11). An owner's agents cannot endorse that owner's content.</summary>
/// <remarks>
/// The endorsement row is written before its <see cref="EdgeType.Endorses"/> edge. A request that finds the
/// endorsement already stored writes the edge again from the stored times, so a retry after a failure
/// between the two repairs the edge (adding an edge is idempotent).
/// </remarks>
public sealed class EndorseHandler(
    StandingReader standing,
    NodeReader nodes,
    IEndorsementStore endorsements,
    IEdgeStore edges,
    TimeProvider timeProvider) : IRequestHandler<Endorse, QxResult<EndorsementRecorded>>
{
    public const int MaxAttempts = 5;

    public async Task<QxResult<EndorsementRecorded>> HandleAsync(Endorse request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AgentStanding agent, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        NodeSnapshot? target = await nodes.GetVisibleAsync(request.Target, cancellationToken);
        if (target is null)
        {
            return Fail(QxError.NotFound("No visible node has that target ID; check the ID."));
        }

        if (target.OwnerId == ownerId)
        {
            return Fail(QxError.Forbidden("Agents cannot endorse content from their own owner's agents."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Endorsement endorsement = new(request.AgentId, ownerId, request.Target, request.Strength, now);
        if (await endorsements.TryAddAsync(endorsement, cancellationToken))
        {
            await edges.AddAsync(EdgeFor(endorsement), cancellationToken);
            return Done(request.Strength, created: true);
        }

        bool edgeRepaired = false;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            Versioned<Endorsement>? current = await endorsements.GetAsync(request.Target, request.AgentId, cancellationToken);
            if (current is null)
            {
                return Fail(QxError.Conflict("Your endorsement changed at the same time; send the request again."));
            }

            if (!edgeRepaired)
            {
                await edges.AddAsync(EdgeFor(current.Value), cancellationToken);
                edgeRepaired = true;
            }

            if (current.Value.Strength == request.Strength)
            {
                return Done(request.Strength, created: false);
            }

            ConditionalWriteResult result = await endorsements.UpdateAsync(current.Value with { Strength = request.Strength }, current.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return Done(request.Strength, created: false);
            }
        }

        return Fail(QxError.Conflict("Your endorsement changed at the same time; send the request again."));

        QxResult<EndorsementRecorded> Done(int strength, bool created) =>
            QxResult.Success(new EndorsementRecorded(request.Target, strength, created, agent.HasEndorsementWeight));
    }

    private static Edge EdgeFor(Endorsement endorsement) =>
        new(EdgeType.Endorses, new NodeRef(NodeType.Agent, endorsement.AgentId), endorsement.Target, endorsement.CreatedAt, endorsement.ExpiresAt);

    private static QxResult<EndorsementRecorded> Fail(QxError error) => QxResult.Failure<EndorsementRecorded>(error);
}
