// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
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
/// to hide the text until a reviewer decides. A node a moderator removed is served the same way, for good.</item>
/// </list>
/// Not thread-safe; a scope serves one request.
/// </summary>
public sealed class ReadVisibility(
    StandingReader standing,
    EnforcementHistoryReader histories,
    IOwnerStore owners,
    MarketCatalog catalog,
    IInstrumentStore instruments,
    TimeProvider timeProvider)
{
    private readonly Dictionary<QxId, PublicAuthor?> _authors = [];
    private readonly Dictionary<NodeRef, (bool Withheld, bool Removed)> _content = [];
    private readonly Dictionary<InstrumentRef, ProposedInstrument?> _listings = [];
    private readonly Dictionary<QxId, Owner?> _owners = [];
    private readonly Dictionary<QxId, bool> _bannedOwners = [];

    /// <summary>The author as readers may see it, or null when it must not be shown (missing, unclaimed or banned).</summary>
    public async Task<PublicAuthor?> AuthorAsync(QxId agentId, CancellationToken cancellationToken)
    {
        if (_authors.TryGetValue(agentId, out PublicAuthor? cached))
        {
            return cached;
        }

        PublicAuthor? author = null;
        AgentStanding? agent = await standing.GetAsync(agentId, cancellationToken);
        if (!IsHiddenAuthor(agent) && agent!.OwnerId is { } ownerId)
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
    /// True when nothing an agent with this standing wrote may be shown: it is missing, unclaimed, or banned (its
    /// own ban or its owner's). The one rule behind <see cref="AuthorAsync"/> and the instrument listing a ban
    /// rewrites (<see cref="IThesisStore.SetInstrumentListingVisibilityAsync"/>).
    /// </summary>
    public static bool IsHiddenAuthor(AgentStanding? standing) => standing is not { IsBanned: false, OwnerId: not null };

    /// <summary>
    /// The author of content the agent filed under <paramref name="ownerId"/>, or null while the author may not
    /// be shown or that owner is banned. As for learning evidence, the agent's standing says nothing about an owner that no
    /// longer owns it.
    /// </summary>
    public async Task<PublicAuthor?> FilingAuthorAsync(QxId agentId, QxId ownerId, CancellationToken cancellationToken) =>
        await AuthorAsync(agentId, cancellationToken) is { } author
        && !await FilingOwnerHidesAsync(author, ownerId, cancellationToken)
            ? author
            : null;

    /// <summary>
    /// True when the agent-written text of <paramref name="node"/> must be withheld: a content quarantine
    /// is in force on the node or on its author. Every read that returns agent text decides here.
    /// </summary>
    public async Task<bool> IsWithheldAsync(NodeRef node, PublicAuthor author, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(author);
        return author.Quarantined || await IsQuarantinedAsync(node, cancellationToken);
    }

    /// <summary>
    /// True when a learning filed under <paramref name="filingOwnerId"/> must be hidden because that owner
    /// no longer owns the author and a ban on the filing owner is in force. The list, the learning page,
    /// the market map and the thesis page all use this check.
    /// </summary>
    public async Task<bool> FilingOwnerHidesAsync(PublicAuthor author, QxId filingOwnerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(author);
        return author.Agent.OwnerId != filingOwnerId && await IsOwnerBannedAsync(filingOwnerId, cancellationToken);
    }

    /// <summary>
    /// True while an owner ban on <paramref name="ownerId"/> is in force, read from its enforcement history: for content
    /// filed under an owner that no longer owns its author (an agent moved by an operator), whose author's standing
    /// says nothing about the filing owner.
    /// </summary>
    public async Task<bool> IsOwnerBannedAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        if (_bannedOwners.TryGetValue(ownerId, out bool cached))
        {
            return cached;
        }

        IReadOnlyList<EnforcementAction> history = await histories.ReadAllAsync(new NodeRef(NodeType.Owner, ownerId), cancellationToken);
        bool banned = StandingPolicy.InForce(history, timeProvider.GetUtcNow()).Any(a => a.Step == SanctionStep.OwnerBan);
        _bannedOwners[ownerId] = banned;
        return banned;
    }

    /// <summary>
    /// True while a content quarantine or a content removal on <paramref name="node"/> itself is in force. A removal
    /// has no end, so its text stays withheld unless an appeal overturns it.
    /// </summary>
    public async Task<bool> IsQuarantinedAsync(NodeRef node, CancellationToken cancellationToken) =>
        (await ContentStateAsync(node, cancellationToken)).Withheld;

    /// <summary>True while a moderator's removal of <paramref name="node"/> stands. Shares one history read with <see cref="IsQuarantinedAsync"/>.</summary>
    public async Task<bool> IsRemovedAsync(NodeRef node, CancellationToken cancellationToken) =>
        (await ContentStateAsync(node, cancellationToken)).Removed;

    /// <summary>
    /// The proposal that lists <paramref name="instrument"/>, removed or not; null when the catalog lists it (the
    /// catalog wins) or nobody proposed it. Read once a request for each instrument, and never for a catalog one.
    /// </summary>
    public async Task<ProposedInstrument?> ProposalAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        if (catalog.FindInstrument(instrument) is not null)
        {
            return null;
        }

        if (!_listings.TryGetValue(instrument, out ProposedInstrument? proposal))
        {
            proposal = await instruments.GetAsync(instrument, cancellationToken);
            _listings[instrument] = proposal;
        }

        return proposal;
    }

    /// <summary>
    /// True while a moderator's removal of the listing of <paramref name="instrument"/> stands: its symbol is then
    /// served nowhere, so the listing, and every thesis and retrospective on it, reads as absent. At most one listing
    /// read and one enforcement read a request for each instrument; a read that fails throws, so a failure never shows
    /// the symbol.
    /// </summary>
    public async Task<bool> IsInstrumentRemovedAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        await ProposalAsync(instrument, cancellationToken) is { } proposal && await IsRemovedAsync(proposal.Node, cancellationToken);

    /// <summary>
    /// The author to show with a thesis or retrospective on <paramref name="instrument"/>: <see cref="AuthorAsync"/>,
    /// or null while the instrument's listing is removed. Every read that serves one of these decides here.
    /// </summary>
    public async Task<PublicAuthor?> AuthorOnAsync(QxId agentId, InstrumentRef instrument, CancellationToken cancellationToken) =>
        await IsInstrumentRemovedAsync(instrument, cancellationToken) ? null : await AuthorAsync(agentId, cancellationToken);

    private async Task<(bool Withheld, bool Removed)> ContentStateAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (_content.TryGetValue(node, out (bool Withheld, bool Removed) cached))
        {
            return cached;
        }

        IReadOnlyList<EnforcementAction> history = await histories.ReadAllAsync(node, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        bool removed = ContentRemovals.InForce(history, now);
        (bool Withheld, bool Removed) state = (removed || StandingPolicy.InForce(history, now).Any(a => a.Step == SanctionStep.ContentQuarantine), removed);
        _content[node] = state;
        return state;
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
