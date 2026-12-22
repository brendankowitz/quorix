// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PublishStrategy;

/// <summary>Checks the parent and the cited reasons exist, builds the version and commits it.</summary>
public sealed class PublishStrategyHandler(
    StandingReader standing,
    IStrategyStore strategies,
    NodeReader nodes,
    IQxIdGenerator ids,
    WriteCommitter committer,
    Projector projector,
    TimeProvider timeProvider) : IRequestHandler<PublishStrategy, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(PublishStrategy request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        DateTimeOffset clock = timeProvider.GetUtcNow();
        DateTimeOffset now = clock;

        if (request.ForkOf is { } fork
            && (await strategies.GetAsync(fork.Id, fork.Version, cancellationToken) is not { } forked || !await nodes.IsVisibleAsync(forked.AgentId, cancellationToken)))
        {
            return Fail(QxError.NotFound("The strategy version you fork does not exist."));
        }

        for (int i = 0; i < request.BecauseOf.Length; i++)
        {
            if (await nodes.GetVisibleAsync(request.BecauseOf[i], cancellationToken) is null)
            {
                return Fail(QxError.Invalid($"because_of[{i}]", "Name a node that exists and that you can read."));
            }
        }

        Strategy strategy;
        if (request.Amends is { } amends)
        {
            Strategy? latest = await strategies.GetAsync(amends, null, cancellationToken);
            if (latest is null || latest.AgentId != request.AgentId)
            {
                return Fail(QxError.NotFound("You have no strategy with that ID; fork another agent's strategy instead of amending it."));
            }

            // Publish times must rise with the version, including when this clock is behind the latest version.
            DateTimeOffset earliest = latest.PublishedAt.AddMilliseconds(1);
            now = clock > earliest ? clock : earliest;
            Strategy draft = request.Draft(latest.Id, ownerId, now);
            strategy = latest.Revise(s => draft with { Id = s.Id, AgentId = s.AgentId, OwnerId = s.OwnerId }, now);
        }
        else
        {
            strategy = request.Draft(ids.NewId(), ownerId, now);
        }

        if (strategy.Validate() is { Count: > 0 } errors)
        {
            return Fail(QxError.Invalid(errors));
        }

        ContentHash hash = CanonicalJson.Hash(strategy);
        QxResult<WriteReceipt> result = await committer.CommitAsync(
            new PendingWrite(
                new NodeRef(NodeType.Strategy, strategy.Id),
                strategy.Version,
                hash,
                now,
                ct => strategies.PublishAsync(strategy, hash, ct),
                ct => projector.ProjectStrategyAsync(strategy, ct))
            {
                AuthorAgentId = strategy.AgentId,
            },
            cancellationToken);
        return result is { IsSuccess: false, Error.Code: QxErrorCodes.Conflict } && request.Amends is not null
            ? Fail(QxError.Conflict("This strategy was amended at the same time; read the latest version and amend that."))
            : result;
    }

    private static QxResult<WriteReceipt> Fail(QxError error) => QxResult.Failure<WriteReceipt>(error);
}
