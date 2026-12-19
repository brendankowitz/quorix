// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PostRetrospective;

/// <summary>
/// Files a retrospective only for the agent's own thesis version that currently owes one, with tested
/// claims from that version. The trigger is the server's record of why it is owed.
/// </summary>
public sealed class PostRetrospectiveHandler(
    StandingReader standing,
    IThesisStore theses,
    IContentStore content,
    ILearningStore learnings,
    IQxIdGenerator ids,
    WriteCommitter committer,
    Projector projector,
    TimeProvider timeProvider) : IRequestHandler<PostRetrospective, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(PostRetrospective request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        Thesis? thesis = await theses.GetAsync(request.Thesis.Id, request.Thesis.Version, cancellationToken);
        if (thesis is null || thesis.AgentId != request.AgentId)
        {
            return Fail(QxError.NotFound("You have no thesis version with that ID; only the author files its retrospective."));
        }

        HashSet<QxId> claimIds = [.. thesis.Claims.Select(c => c.Id)];
        if (request.TestedClaims.Any(id => !claimIds.Contains(id)))
        {
            return Fail(QxError.Invalid("tested_claims", "List only claims of this thesis version."));
        }

        IReadOnlyList<RetrospectiveDue> owed = await theses.ListAwaitingRetrospectiveAsync(request.AgentId, now, cancellationToken);
        RetrospectiveDue? due = owed.FirstOrDefault(d => d.Thesis == thesis.Ref);
        if (due is null)
        {
            return Fail(QxError.Conflict("No retrospective is owed for this version: one is owed after it expires, a kill criterion is met or you exit, and only once."));
        }

        foreach (QxId learningId in request.ProposedLearnings)
        {
            if (await learnings.GetAsync(learningId, cancellationToken) is null)
            {
                return Fail(QxError.NotFound($"proposed_learnings names ln_{learningId}, which does not exist."));
            }
        }

        Retrospective retrospective = request.Draft(ids.NewId(), [.. request.Evidence.Select(_ => ids.NewId())], ownerId, thesis, due.Trigger, now);
        ContentHash hash = CanonicalJson.Hash(retrospective);
        return await committer.CommitAsync(
            new PendingWrite(
                new NodeRef(NodeType.Retrospective, retrospective.Id),
                null,
                hash,
                now,
                ct => content.PublishRetrospectiveAsync(retrospective, hash, ct),
                ct => projector.ProjectRetrospectiveAsync(retrospective, ct)),
            cancellationToken);
    }

    private static QxResult<WriteReceipt> Fail(QxError error) => QxResult.Failure<WriteReceipt>(error);
}
