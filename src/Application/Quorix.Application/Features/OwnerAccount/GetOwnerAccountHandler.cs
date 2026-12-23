// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>
/// Reads the owner, its agents (an owner holds a handful) and the enforcement history of each. A removal of content
/// one of its agents wrote is recorded against the content, so it is found through the notice the agent got
/// (<see cref="RemovalNotices"/>) and listed with its current appeal state, where the owner can appeal it.
/// </summary>
public sealed class GetOwnerAccountHandler(IOwnerStore owners, IAgentStore agents, IEnforcementStore enforcement, EnforcementHistoryReader histories) : IRequestHandler<GetOwnerAccount, QxResult<OwnerAccountView>>
{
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

        foreach (EnforcementAction notice in sanctions.ToArray())
        {
            if (await RemovalNotices.RemovalAsync(histories, notice, cancellationToken) is { } removal)
            {
                sanctions.Add(removal);
            }
        }

        return QxResult.Success(new OwnerAccountView(
            owner,
            [.. mine],
            [.. sanctions.OrderByDescending(s => s.Id)]));
    }
}
