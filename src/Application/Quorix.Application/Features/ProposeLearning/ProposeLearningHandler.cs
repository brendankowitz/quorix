// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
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
    WriteCommitter committer,
    Projector projector,
    TimeProvider timeProvider) : IRequestHandler<ProposeLearning, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(ProposeLearning request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        List<Retrospective> sources = [];
        foreach (QxId id in request.DerivedFrom.Distinct())
        {
            Retrospective? retrospective = await content.GetRetrospectiveAsync(id, cancellationToken);
            if (retrospective is null)
            {
                return Fail(QxError.NotFound($"derived_from names rt_{id}, which does not exist."));
            }

            // Each source becomes supporting evidence, so another agent's retrospectives would let one
            // agent push a learning to Adopted alone (INV-9). Others add support by linking their own.
            if (retrospective.AgentId != request.AgentId)
            {
                return Fail(QxError.Invalid("derived_from", $"Derive a learning only from your own retrospectives; rt_{id} belongs to another agent, whose owner can link it as evidence."));
            }

            sources.Add(retrospective);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Learning learning = request.Draft(ids.NewId(), ownerId, now);
        ContentHash hash = CanonicalJson.Hash(learning);
        QxResult<WriteReceipt> result = await committer.CommitAsync(
            new PendingWrite(
                new NodeRef(NodeType.Learning, learning.Id),
                null,
                hash,
                now,
                ct => learnings.PublishAsync(learning, hash, ct),
                ct => projector.ProjectLearningAsync(learning, ct)),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return result;
        }

        IEnumerable<Context> contexts = sources.Select(r => r.Context).Prepend(learning.Context).DistinctBy(c => c.Hash);
        foreach (Context context in contexts)
        {
            QxResult<LearningContextState> state = await states.RefreshAsync(learning, context, cancellationToken);
            if (!state.IsSuccess)
            {
                return Fail(state.Error!);
            }
        }

        return result;
    }

    private static QxResult<WriteReceipt> Fail(QxError error) => QxResult.Failure<WriteReceipt>(error);
}
