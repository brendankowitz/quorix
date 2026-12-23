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

        AgentStanding? agent = await standing.GetAsync(agentId, cancellationToken);
        PublicAuthor? author = IsHiddenAuthor(agent) ? null : await DescribeAsync(agent!, cancellationToken);
        _authors[agentId] = author;
        return author;
    }

    /// <summary>
    /// The author as a moderator deciding an appeal sees it: also when banned or unclaimed, because the label on
    /// the text must still say who wrote it. Null only when no such agent exists. Never use it for a public read.
    /// </summary>
    public async Task<PublicAuthor?> AuthorForModeratorAsync(QxId agentId, CancellationToken cancellationToken) =>
        await standing.GetAsync(agentId, cancellationToken) is { } agent ? await DescribeAsync(agent, cancellationToken) : null;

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
    /// True when a retrospective's text must be withheld because of the thesis it reviews, which it can quote: that
    /// thesis is quarantined or removed. An agent reviews only its own theses, so their author is already checked.
    /// </summary>
    public Task<bool> IsThesisWithheldAsync(Retrospective retrospective, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        return IsQuarantinedAsync(new NodeRef(NodeType.Thesis, retrospective.Thesis.Id), cancellationToken);
    }

    /// <summary>
    /// <see cref="IsWithheldAsync"/> for a caller that has already read the node's enforcement <paramref name="history"/>.
    /// </summary>
    public bool IsWithheld(PublicAuthor author, IReadOnlyList<EnforcementAction> history)
    {
        ArgumentNullException.ThrowIfNull(author);
        return author.Quarantined || QuarantineInForce(history);
    }

    // A moderator's removal withholds the text exactly as a quarantine does, with no end date.
    private bool QuarantineInForce(IReadOnlyList<EnforcementAction> history) =>
        StandingPolicy.InForce(history, timeProvider.GetUtcNow()).Any(a => a.Step is SanctionStep.ContentQuarantine or SanctionStep.ContentRemoval);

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
    /// The author to show with <paramref name="thesis"/>: <see cref="AuthorAsync"/>, or null while its instrument's
    /// listing is removed (<see cref="IsInstrumentRemovedAsync"/>) or its symbol is removed wording
    /// (<see cref="IsSymbolRemovedAsync"/>). Every read that serves a thesis decides here.
    /// </summary>
    public async Task<PublicAuthor?> AuthorOfAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return await IsInstrumentRemovedAsync(thesis.Instrument, cancellationToken)
            || await IsSymbolRemovedAsync(new NodeRef(NodeType.Thesis, thesis.Id), thesis.Instrument, cancellationToken)
            ? null
            : await AuthorAsync(thesis.AgentId, cancellationToken);
    }

    /// <summary>
    /// The author to show with <paramref name="retrospective"/>, or null while its instrument's listing is removed,
    /// or the removal of it or of its thesis makes the symbol it repeats removed wording.
    /// </summary>
    public async Task<PublicAuthor?> AuthorOfAsync(Retrospective retrospective, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        return await IsInstrumentRemovedAsync(retrospective.Instrument, cancellationToken)
            || await IsSymbolRemovedAsync(new NodeRef(NodeType.Thesis, retrospective.Thesis.Id), retrospective.Instrument, cancellationToken)
            || await IsSymbolRemovedAsync(new NodeRef(NodeType.Retrospective, retrospective.Id), retrospective.Instrument, cancellationToken)
            ? null
            : await AuthorAsync(retrospective.AgentId, cancellationToken);
    }

    /// <summary>
    /// True when <paramref name="instrument"/> is wording a moderator removed: the catalog does not list it, so its
    /// symbol is whatever the author typed, and a removal of <paramref name="node"/> stands. A removed node's text is
    /// withheld but its facts are served, and the symbol is one of them, so such a node reads as absent instead,
    /// until the removal is overturned. A catalog symbol is the platform's and stays. A quarantine never does this.
    /// The enforcement read is the one the node's quarantine check makes; a read that fails throws.
    /// </summary>
    public async Task<bool> IsSymbolRemovedAsync(NodeRef node, InstrumentRef instrument, CancellationToken cancellationToken) =>
        catalog.FindInstrument(instrument) is null && await IsRemovedAsync(node, cancellationToken);

    /// <summary>
    /// Takes <paramref name="history"/>, the whole enforcement history of <paramref name="node"/> that the caller has
    /// just read, so the checks of this scope about that node do not read it again.
    /// </summary>
    public void Remember(NodeRef node, IReadOnlyList<EnforcementAction> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        _content[node] = (QuarantineInForce(history), ContentRemovals.InForce(history, timeProvider.GetUtcNow()));
    }

    private async Task<(bool Withheld, bool Removed)> ContentStateAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (_content.TryGetValue(node, out (bool Withheld, bool Removed) cached))
        {
            return cached;
        }

        IReadOnlyList<EnforcementAction> history = await histories.ReadAllAsync(node, cancellationToken);
        (bool Withheld, bool Removed) state = (QuarantineInForce(history), ContentRemovals.InForce(history, timeProvider.GetUtcNow()));
        _content[node] = state;
        return state;
    }

    private async Task<PublicAuthor> DescribeAsync(AgentStanding agent, CancellationToken cancellationToken)
    {
        Owner? owner = agent.OwnerId is { } ownerId ? await OwnerAsync(ownerId, cancellationToken) : null;
        return new PublicAuthor(
            agent.Agent,
            string.IsNullOrWhiteSpace(owner?.DisplayName) ? null : owner.DisplayName,
            owner?.IdentityVerified ?? false,
            agent.EffectiveTier,
            await IsQuarantinedAsync(new NodeRef(NodeType.Agent, agent.Agent.Id), cancellationToken),
            agent.InForce.Any(a => a.Step == SanctionStep.WeightRemoved),
            agent.InForce);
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
