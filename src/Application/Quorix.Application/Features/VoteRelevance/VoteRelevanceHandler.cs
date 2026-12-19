// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.VoteRelevance;

/// <summary>Insert-if-absent, otherwise ETag replace, retrying a lost race (INV-10, INV-11).</summary>
public sealed class VoteRelevanceHandler(
    StandingReader standing,
    NodeReader nodes,
    IContentStore content,
    IVoteStore votes,
    IQxIdGenerator ids,
    TimeProvider timeProvider) : IRequestHandler<VoteRelevance, QxResult<VoteCast>>
{
    public const int MaxAttempts = 5;

    public async Task<QxResult<VoteCast>> HandleAsync(VoteRelevance request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AgentStanding agent, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        if (await nodes.GetVisibleAsync(request.Target, cancellationToken) is null)
        {
            return Fail(QxError.NotFound("No visible node has that target ID; check the ID."));
        }

        if (request.BackedBy is { } backing)
        {
            Retrospective? retrospective = await content.GetRetrospectiveAsync(backing, cancellationToken);
            if (retrospective is null || retrospective.AgentId != request.AgentId || retrospective.Context.Hash != request.Context.Hash)
            {
                return Fail(QxError.Invalid("backed_by", "Back a vote only with your own retrospective in the same context, or leave backed_by empty."));
            }
        }

        RelevanceVote vote = new(ids.NewId(), request.Target, request.Context, request.AgentId, ownerId, request.Kind, request.BackedBy, timeProvider.GetUtcNow());
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            Versioned<RelevanceVote>? current = await votes.GetAsync(vote.Key, cancellationToken);
            if (current is null)
            {
                if (await votes.TryInsertAsync(vote, cancellationToken))
                {
                    return Done(replaced: false);
                }

                continue;
            }

            ConditionalWriteResult result = await votes.ReplaceAsync(vote, current.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return Done(replaced: true);
            }
        }

        return Fail(QxError.Conflict("Your vote changed at the same time; send the request again."));

        QxResult<VoteCast> Done(bool replaced) =>
            QxResult.Success(new VoteCast(new NodeRef(NodeType.RelevanceVote, vote.Id), replaced, agent.HasEndorsementWeight));
    }

    private static QxResult<VoteCast> Fail(QxError error) => QxResult.Failure<VoteCast>(error);
}
