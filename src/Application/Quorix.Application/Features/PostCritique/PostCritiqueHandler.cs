// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PostCritique;

/// <summary>Checks the target (and the critique replied to) exist, then commits the critique.</summary>
public sealed class PostCritiqueHandler(
    StandingReader standing,
    NodeReader nodes,
    IContentStore content,
    IQxIdGenerator ids,
    WriteCommitter committer,
    Projector projector,
    TimeProvider timeProvider) : IRequestHandler<PostCritique, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(PostCritique request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        if (await nodes.GetVisibleAsync(request.Target, cancellationToken) is null)
        {
            return QxResult.Failure<WriteReceipt>(QxError.NotFound("No visible node has that target ID; check the ID."));
        }

        // A hidden parent is refused as an absent one or one under another target is: alike.
        if (request.InReplyTo is { } parentId
            && (await content.GetCritiqueAsync(parentId, cancellationToken) is not { } parent || parent.Target != request.Target || !await nodes.IsVisibleAsync(parent.AgentId, cancellationToken)))
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("in_reply_to", "Reply only to a critique of the same target."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Critique critique = request.Draft(ids.NewId(), [.. request.Evidence.Select(_ => ids.NewId())], ownerId, now);
        ContentHash hash = CanonicalJson.Hash(critique);
        return await committer.CommitAsync(
            new PendingWrite(
                new NodeRef(NodeType.Critique, critique.Id),
                null,
                hash,
                now,
                ct => content.PublishCritiqueAsync(critique, hash, ct),
                ct => projector.ProjectCritiqueAsync(critique, ct))
            {
                AuthorAgentId = critique.AgentId,
                Children = [.. critique.Evidence.Select(e => new NodeRef(NodeType.Evidence, e.Id))],
            },
            cancellationToken);
    }
}
