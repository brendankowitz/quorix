// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ProposeLearning;

/// <summary>
/// Requires every source retrospective to exist and at least one to be the agent's own, commits the
/// learning, then computes its status in its own context and in each source retrospective's context.
/// </summary>
public sealed class ProposeLearningHandler(
    StandingReader standing,
    IContentStore content,
    ILearningStore learnings,
    LearningStateService states,
    IQxIdGenerator ids,
    QuotaCharger quota,
    WriteCommitter committer,
    Projector projector,
    TimeProvider timeProvider) : IRequestHandler<ProposeLearning, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(ProposeLearning request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        // Each source becomes supporting evidence, so another agent's retrospectives would let one agent push
        // a learning to Adopted alone (INV-9); others add support by linking their own. An absent, hidden or
        // another agent's retrospective gets the same refusal, so it never tells which of them it was.
        for (int i = 0; i < request.DerivedFrom.Length; i++)
        {
            if (await content.GetRetrospectiveAsync(request.DerivedFrom[i], cancellationToken) is not { } retrospective
                || retrospective.AgentId != request.AgentId)
            {
                return Fail(QxError.Invalid($"derived_from[{i}]", "Derive a learning only from your own retrospectives; another agent's owner can link theirs as evidence."));
            }
        }

        if (await quota.ChargeAsync(request.AgentId, QuotaKind.Learnings, cancellationToken) is { } refusal)
        {
            return Fail(refusal);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Learning learning = request.Draft(ids.NewId(), ownerId, now);
        ContentHash hash = CanonicalJson.Hash(learning);

        // The context states are projection work: a crash before they are saved leaves the accepted
        // message, and its replay saves them (ReplayAcceptedWriteHandler runs the same refresh). A failed
        // refresh fails the projection, so the write is left to the replay, and is reported here.
        QxError? refreshError = null;
        async Task ProjectAsync(CancellationToken ct)
        {
            await projector.ProjectLearningAsync(learning, ct);
            QxResult<ImmutableArray<LearningContextState>> saved = await states.RefreshProposedAsync(learning, ct);
            if (!saved.IsSuccess)
            {
                refreshError = saved.Error;
                throw new InvalidOperationException($"The context states of learning {learning.Id} were not saved: {saved.Error!.Message}");
            }
        }

        try
        {
            return await committer.CommitAsync(
                new PendingWrite(
                    new NodeRef(NodeType.Learning, learning.Id),
                    null,
                    hash,
                    now,
                    ct => learnings.PublishAsync(learning, hash, ct),
                    ProjectAsync)
                {
                    AuthorAgentId = learning.AgentId,
                },
                cancellationToken);
        }
        catch (InvalidOperationException) when (refreshError is not null)
        {
            return Fail(refreshError);
        }
    }

    private static QxResult<WriteReceipt> Fail(QxError error) => QxResult.Failure<WriteReceipt>(error);
}
