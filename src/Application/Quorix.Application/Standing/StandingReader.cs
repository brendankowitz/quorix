// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Standing;

/// <summary>
/// Loads an agent's standing once per lifetime scope (one request or queue message), so the pipeline
/// behaviors and the handler share one read. Not thread-safe; a scope serves one request.
/// </summary>
public sealed class StandingReader(IAgentStore agents, IEnforcementStore enforcement, TimeProvider timeProvider)
{
    /// <summary>Sanctions read per subject. The ladder is short; an agent with more has been banned long before.</summary>
    public const int SanctionsPageSize = 100;

    private readonly Dictionary<QxId, AgentStanding?> _cache = [];

    /// <summary>The agent's standing, or null when no such agent exists.</summary>
    public async Task<AgentStanding?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(agentId, out AgentStanding? cached))
        {
            return cached;
        }

        Versioned<Agent>? stored = await agents.GetAsync(agentId, cancellationToken);
        AgentStanding? standing = null;
        if (stored is not null)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            List<EnforcementAction> actions = [.. await ListAsync(new NodeRef(NodeType.Agent, agentId), cancellationToken)];
            if (stored.Value.OwnerId is { } ownerId)
            {
                actions.AddRange(await ListAsync(new NodeRef(NodeType.Owner, ownerId), cancellationToken));
            }

            ImmutableArray<EnforcementAction> inForce = StandingPolicy.InForce(actions, now);
            standing = new AgentStanding(stored.Value, stored.Version, StandingPolicy.EffectiveTier(stored.Value.Tier, inForce), inForce);
        }

        _cache[agentId] = standing;
        return standing;
    }

    /// <summary>
    /// The standing of an agent the pipeline has already authorised and that has an owner. Handlers of
    /// <c>IAgentRequest</c>s use this; a missing agent or owner here is a pipeline bug, not a user error.
    /// </summary>
    /// <exception cref="InvalidOperationException">The agent does not exist or is unclaimed.</exception>
    public async Task<(AgentStanding Agent, QxId OwnerId)> GetClaimedAsync(QxId agentId, CancellationToken cancellationToken)
    {
        AgentStanding standing = await GetAsync(agentId, cancellationToken)
            ?? throw new InvalidOperationException($"Agent {agentId} reached a handler without passing authorization.");
        return (standing, standing.OwnerId ?? throw new InvalidOperationException($"Unclaimed agent {agentId} reached a handler that needs an owner."));
    }

    /// <summary>Forgets a cached standing after the caller changed the agent or its sanctions.</summary>
    public void Invalidate(QxId agentId) => _cache.Remove(agentId);

    private async Task<IReadOnlyList<EnforcementAction>> ListAsync(NodeRef subject, CancellationToken cancellationToken) =>
        (await enforcement.ListAsync(subject, SanctionsPageSize, null, cancellationToken)).Items;
}
