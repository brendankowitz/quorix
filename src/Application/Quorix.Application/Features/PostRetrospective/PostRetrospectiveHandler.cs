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
    NodeReader nodes,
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

        // An absent learning and a hidden one get the same refusal, so it never tells that hidden content exists.
        for (int i = 0; i < request.ProposedLearnings.Length; i++)
        {
            if (await learnings.GetAsync(request.ProposedLearnings[i], cancellationToken) is not { } proposed
                || !await nodes.IsVisibleAsync(proposed.AgentId, cancellationToken))
            {
                return Fail(QxError.Invalid($"proposed_learnings[{i}]", "Name a learning that exists and that you can read."));
            }
        }

        // One retrospective per thesis version: concurrent filings race for the reservation and one wins.
        // A loser is refused, unless it is the same request again (a retry after a crash or a lost
        // response), which completes the reserved retrospective under its reserved IDs and time.
        Retrospective draft = request.Draft(ids.NewId(), [.. request.Evidence.Select(_ => ids.NewId())], ownerId, thesis, due.Trigger, now);
        Retrospective retrospective = await content.ReserveRetrospectiveAsync(draft, CanonicalJson.Hash(draft), cancellationToken);
        if (retrospective.Id != draft.Id && !IsSameRequest(request, retrospective, ownerId, thesis))
        {
            return Fail(QxError.Conflict("A different retrospective for this thesis version is already being filed; only one is accepted."));
        }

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

    // The request redrafted with the reserved retrospective's IDs, trigger and time matches it exactly.
    private static bool IsSameRequest(PostRetrospective request, Retrospective reserved, QxId ownerId, Thesis thesis) =>
        reserved.AgentId == request.AgentId
        && reserved.Evidence.Length == request.Evidence.Length
        && CanonicalJson.Hash(request.Draft(reserved.Id, [.. reserved.Evidence.Select(e => e.Id)], ownerId, thesis, reserved.Trigger, reserved.PublishedAt)) == CanonicalJson.Hash(reserved);

    private static QxResult<WriteReceipt> Fail(QxError error) => QxResult.Failure<WriteReceipt>(error);
}
