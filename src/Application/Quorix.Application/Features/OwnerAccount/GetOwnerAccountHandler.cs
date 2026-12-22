// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>Reads the owner, its agents (an owner holds a handful) and the enforcement history of each.</summary>
public sealed class GetOwnerAccountHandler(
    IOwnerStore owners,
    IAgentStore agents,
    IEnforcementStore enforcement,
    IContentQuarantineStore quarantines,
    ContentAuthors authors,
    TimeProvider timeProvider) : IRequestHandler<GetOwnerAccount, QxResult<OwnerAccountView>>
{
    /// <summary>The most content quarantines the account page shows.</summary>
    public const int MaxContentQuarantines = 20;

    private const int PointerPageSize = 25;

    /// <summary>The most pointer pages read for one agent. A stale pointer does not earn an unbounded scan.</summary>
    private const int MaxPointerPages = 4;

    public async Task<QxResult<OwnerAccountView>> HandleAsync(GetOwnerAccount request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await owners.GetAsync(request.OwnerId, cancellationToken) is not { Value: { } owner })
        {
            return QxResult.Failure<OwnerAccountView>(QxError.NotFound("This owner no longer exists."));
        }

        IReadOnlyList<Agent> mine = await OwnerAgents.ReadAllAsync(owners, agents, request.OwnerId, cancellationToken);

        List<EnforcementAction> sanctions = [.. await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Owner, owner.Id), cancellationToken)];
        foreach (Agent agent in mine)
        {
            sanctions.AddRange(await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agent.Id), cancellationToken));
        }

        (List<ContentQuarantineListing> content, bool more) = await ReadContentAsync(mine, cancellationToken);
        return QxResult.Success(new OwnerAccountView(
            owner,
            [.. mine],
            [.. sanctions.OrderByDescending(s => s.Id)],
            [.. content],
            more));
    }

    private async Task<(List<ContentQuarantineListing> Shown, bool More)> ReadContentAsync(IReadOnlyList<Agent> mine, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset notBefore = now - SanctionPolicy.AppealWindow;
        List<(Agent Agent, ContentQuarantinePointer Pointer)> pointers = [];
        bool truncated = false;

        // Pointers already carry the start time, so collect them before the node and history reads.
        foreach (Agent agent in mine)
        {
            string? token = null;
            for (int pageNumber = 0; pageNumber < MaxPointerPages; pageNumber++)
            {
                Page<ContentQuarantinePointer> page = await quarantines.ListSinceAsync(agent.Id, notBefore, PointerPageSize, token, cancellationToken);
                foreach (ContentQuarantinePointer pointer in page.Items)
                {
                    pointers.Add((agent, pointer));
                }

                token = page.ContinuationToken;
                if (token is null)
                {
                    break;
                }

                if (pageNumber == MaxPointerPages - 1)
                {
                    truncated = true;
                }
            }
        }

        List<ContentQuarantineListing> shown = [];
        bool more = truncated;
        // One storage read at a time: the default owner holds a few agents, and each checked row costs a node read and a history read.
        foreach ((Agent agent, ContentQuarantinePointer pointer) in pointers.OrderByDescending(row => row.Pointer.StartsAt).ThenByDescending(row => row.Pointer.ActionId))
        {
            if (await TryListAsync(agent, pointer, now, cancellationToken) is not { } listing)
            {
                continue;
            }

            shown.Add(listing);
            if (shown.Count > MaxContentQuarantines)
            {
                more = true;
                shown.RemoveAt(shown.Count - 1);
                break;
            }
        }

        return (shown, more);
    }

    private async Task<ContentQuarantineListing?> TryListAsync(Agent agent, ContentQuarantinePointer pointer, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // A lost home write can leave the pointer behind. The node is then missing, or it holds another agent's content.
        if (await authors.ReadAsync(pointer.Subject, cancellationToken) is not { } author || author != agent.Id)
        {
            return null;
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, pointer.Subject, cancellationToken);
        if (ContentQuarantineLinks.Current(history, pointer.ActionId) is not { } current
            || current.Step != SanctionStep.ContentQuarantine
            || ContentQuarantineLinks.WasWithdrawn(current, now)
            || now - current.StartsAt > SanctionPolicy.AppealWindow)
        {
            return null;
        }

        return new ContentQuarantineListing(
            pointer.ActionId,
            pointer.Subject,
            current.ReasonCode,
            current.StartsAt,
            current.EndsAt,
            current.Appeal,
            TextVisible: !current.IsInForceAt(now));
    }
}
