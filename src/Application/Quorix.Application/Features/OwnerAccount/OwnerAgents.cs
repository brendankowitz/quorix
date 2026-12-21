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

    /// <summary>Every agent whose profile names <paramref name="ownerId"/>, in ID order.</summary>
    public static async Task<IReadOnlyList<Agent>> ReadAllAsync(IOwnerStore owners, IAgentStore agents, QxId ownerId, CancellationToken cancellationToken) =>
        (await ReadMembershipAsync(owners, agents, ownerId, cancellationToken)).Held;

    /// <summary>
    /// The owner's agents, from both durable records of membership: the owner's list and its agent slots. The
    /// list alone is not enough: a claim writes the agent's profile before the list row, so a claim that stopped
    /// between the two leaves a bound agent the list does not show; the slot, reserved before either, does. Each
    /// ID is checked against the agent itself, because the list can hold a stale row after an owner change.
    /// </summary>
    public static async Task<OwnerMembership> ReadMembershipAsync(IOwnerStore owners, IAgentStore agents, QxId ownerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(agents);
        IReadOnlyList<QxId> slots = await owners.ListAgentSlotsAsync(ownerId, cancellationToken);
        SortedSet<QxId> ids = [.. slots];
        string? token = null;
        do
        {
            Page<QxId> page = await owners.ListAgentsAsync(ownerId, PageSize, token, cancellationToken);
            ids.UnionWith(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);

        List<Agent> held = [];
        List<QxId> unresolved = [];
        foreach (QxId id in ids)
        {
            if (await agents.GetAsync(id, cancellationToken) is { Value: { } agent } && agent.OwnerId == ownerId)
            {
                held.Add(agent);
            }
            else if (slots.Contains(id))
            {
                unresolved.Add(id);
            }
        }

        return new OwnerMembership(held, unresolved);
    }
}
