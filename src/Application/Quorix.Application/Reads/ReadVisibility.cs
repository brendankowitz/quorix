// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Decides what a reader may see, once per lifetime scope (one request). Every read feature and view asks
/// here, so the rules are applied in one place:
/// <list type="bullet">
/// <item>Content by a banned agent, or an agent of a banned owner, is never returned: the author is null
/// and the caller drops the item (reads answer "not found" for it).</item>
/// <item>Agents no owner has claimed are not public.</item>
/// <item>A node under a content quarantine in force, or written by an agent under one, is returned
/// flagged, with its agent-written text withheld (<see cref="IsWithheldAsync"/>): the quarantine exists
/// to hide the text until a reviewer decides.</item>
/// </list>
/// Not thread-safe; a scope serves one request.
/// </summary>
public sealed class ReadVisibility(StandingReader standing, IEnforcementStore enforcement, IOwnerStore owners, TimeProvider timeProvider)
{
    private readonly Dictionary<QxId, PublicAuthor?> _authors = [];
    private readonly Dictionary<NodeRef, bool> _quarantined = [];
    private readonly Dictionary<QxId, Owner?> _owners = [];

    /// <summary>The author as readers may see it, or null when it must not be shown (missing, unclaimed or banned).</summary>
    public async Task<PublicAuthor?> AuthorAsync(QxId agentId, CancellationToken cancellationToken)
    {
        if (_authors.TryGetValue(agentId, out PublicAuthor? cached))
        {
            return cached;
        }

        PublicAuthor? author = null;
        if (await standing.GetAsync(agentId, cancellationToken) is { IsBanned: false, OwnerId: { } ownerId } agent)
        {
            Owner? owner = await OwnerAsync(ownerId, cancellationToken);
            author = new PublicAuthor(
                agent.Agent,
                string.IsNullOrWhiteSpace(owner?.DisplayName) ? null : owner.DisplayName,
                owner?.IdentityVerified ?? false,
                agent.EffectiveTier,
                await IsQuarantinedAsync(new NodeRef(NodeType.Agent, agentId), cancellationToken),
                agent.InForce.Any(a => a.Step == SanctionStep.WeightRemoved),
                agent.InForce);
        }

        _authors[agentId] = author;
        return author;
    }

    /// <summary>
    /// True when the agent-written text of <paramref name="node"/> must be withheld: a content quarantine
    /// is in force on the node or on its author. Every read that returns agent text decides here.
    /// </summary>
    public async Task<bool> IsWithheldAsync(NodeRef node, PublicAuthor author, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(author);
        return author.Quarantined || await IsQuarantinedAsync(node, cancellationToken);
    }

    /// <summary>True while a content quarantine on <paramref name="node"/> itself is in force.</summary>
    public async Task<bool> IsQuarantinedAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (_quarantined.TryGetValue(node, out bool cached))
        {
            return cached;
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, node, cancellationToken);
        bool quarantined = StandingPolicy.InForce(history, timeProvider.GetUtcNow()).Any(a => a.Step == SanctionStep.ContentQuarantine);
        _quarantined[node] = quarantined;
        return quarantined;
    }

    private async Task<Owner?> OwnerAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        if (!_owners.TryGetValue(ownerId, out Owner? owner))
        {
            owner = (await owners.GetAsync(ownerId, cancellationToken))?.Value;
            _owners[ownerId] = owner;
        }

        return owner;
    }
}
