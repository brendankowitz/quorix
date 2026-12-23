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
public sealed class StandingReader(IAgentStore agents, EnforcementHistoryReader histories, TimeProvider timeProvider)
{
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
            List<EnforcementAction> actions = [.. await histories.ReadAllAsync(new NodeRef(NodeType.Agent, agentId), cancellationToken)];
            if (stored.Value.OwnerId is { } ownerId)
            {
                actions.AddRange(await histories.ReadAllAsync(new NodeRef(NodeType.Owner, ownerId), cancellationToken));
            }

            // The generation counts every action read, so the tier must rest on all of them too: taken before the reads, the
            // time could leave out a ban recorded meanwhile under the very generation the finished ban has.
            DateTimeOffset now = timeProvider.GetUtcNow();
            ImmutableArray<EnforcementAction> inForce = StandingPolicy.InForceOfRecord(actions, now);
            bool banInForce = inForce.Any(a => a.Step is SanctionStep.AgentBan or SanctionStep.OwnerBan);
            bool settled = (stored.Value.Tier == TrustTier.Banned) == banInForce;
            standing = new AgentStanding(stored.Value, stored.Version, StandingPolicy.EffectiveTier(TrustTierPolicy.Current(stored.Value, actions, now), inForce), inForce)
            {
                Generation = AgentStanding.GenerationOf(stored.Value.OwnerChanges, actions.Count, stored.Value.OwnerId is not null, settled),
            };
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

    /// <summary>
    /// Whether something the agent filed under <paramref name="filingOwnerId"/> (learning evidence, an attestation)
    /// counts, read from storage now, and the generation that orders that decision: the agent's standing generation (its
    /// own and its owner's enforcement histories), plus four per action on the filing owner's history whenever that owner
    /// is not the agent's owner, banned agent or not, so every input of the decision only grows the generation: a later
    /// decision is never ordered below an earlier one because the agent's ban made the filing owner's history look
    /// irrelevant. A null filing owner is the agent's own.
    /// </summary>
    /// <exception cref="InvalidDataException">The agent is not stored: a lost profile must not lift a ban, so nothing is decided until it is repaired.</exception>
    public async Task<(bool Counted, long Generation)> CountedAsync(QxId agentId, QxId? filingOwnerId, CancellationToken cancellationToken)
    {
        Invalidate(agentId);
        AgentStanding author = await GetAsync(agentId, cancellationToken)
            ?? throw new InvalidDataException($"Agent {agentId} filed something but is not stored, so whether it counts cannot be decided.");
        long generation = author.Generation;
        bool counted = !author.IsBanned;
        if (filingOwnerId is not { } filingOwner || author.OwnerId == filingOwner)
        {
            return (counted, generation);
        }

        // The owner who filed it no longer owns the agent; a ban on that owner still removes it.
        IReadOnlyList<EnforcementAction> ownerActions = await histories.ReadAllAsync(new NodeRef(NodeType.Owner, filingOwner), cancellationToken);
        bool ownerBanned = StandingPolicy.InForceOfRecord(ownerActions, timeProvider.GetUtcNow()).Any(a => a.Step == SanctionStep.OwnerBan);
        return (counted && !ownerBanned, generation + (4L * ownerActions.Count));
    }

    /// <summary>Forgets a cached standing after the caller changed the agent or its sanctions.</summary>
    public void Invalidate(QxId agentId) => _cache.Remove(agentId);

    /// <summary>Forgets every cached standing, so a decision that must reflect storage now reads it again.</summary>
    public void InvalidateAll() => _cache.Clear();
}
