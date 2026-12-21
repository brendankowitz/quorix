// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>Reads the agents an owner holds now. An owner holds a handful, so all are read.</summary>
public static class OwnerAgents
{
    private const int PageSize = 100;

    /// <summary>
    /// Every agent whose profile names <paramref name="ownerId"/>, in ID order. The owner's list can hold a stale
    /// row after an owner change, so each is checked against the agent itself.
    /// </summary>
    public static async Task<IReadOnlyList<Agent>> ReadAllAsync(IOwnerStore owners, IAgentStore agents, QxId ownerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(agents);
        List<Agent> held = [];
        string? token = null;
        do
        {
            Page<QxId> page = await owners.ListAgentsAsync(ownerId, PageSize, token, cancellationToken);
            foreach (QxId id in page.Items)
            {
                if (await agents.GetAsync(id, cancellationToken) is { Value: { } agent } && agent.OwnerId == ownerId)
                {
                    held.Add(agent);
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return [.. held.OrderBy(a => a.Id)];
    }
}
