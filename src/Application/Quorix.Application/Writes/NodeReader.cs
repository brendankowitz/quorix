// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Writes;

/// <summary>
/// Reads a node of any stored type by reference (latest version for versioned nodes). A write that names a
/// node the caller supplied uses <see cref="GetVisibleAsync(NodeRef, CancellationToken)"/> or <see cref="IsVisibleAsync"/>, so a node
/// readers may not see (its author or the author's owner banned) is refused exactly as an absent one is:
/// a refusal never tells the caller that hidden content exists.
/// </summary>
public sealed class NodeReader(
    IThesisStore theses,
    IStrategyStore strategies,
    IContentStore content,
    ILearningStore learnings,
    IAgentStore agents,
    IInstrumentStore instruments,
    ReadVisibility visibility)
{
    /// <summary>The node when it exists and readers may see it; null when absent or hidden, alike.</summary>
    public Task<NodeSnapshot?> GetVisibleAsync(NodeRef node, CancellationToken cancellationToken) => GetVisibleAsync(node, null, cancellationToken);

    /// <summary>
    /// One version of a thesis or strategy, or the latest when <paramref name="version"/> is null; other types have no
    /// versions. A public page that follows links reads <paramref name="bounded"/> (<see cref="IThesisStore.GetBoundedAsync"/>).
    /// A write never does: it must be able to name a thesis however long it is.
    /// </summary>
    public async Task<NodeSnapshot?> GetVisibleAsync(NodeRef node, int? version, CancellationToken cancellationToken, bool bounded = false) =>
        await GetAsync(node, version, bounded, cancellationToken) is { } snapshot && await AuthorAsync(snapshot, cancellationToken) is not null ? snapshot : null;

    /// <summary>
    /// The author to show with a node, or null while the node reads as absent. A removed instrument listing reads as
    /// absent, and so does every thesis and retrospective on it, and a removed thesis or retrospective on a symbol the
    /// catalog does not list (<see cref="ReadVisibility.IsSymbolRemovedAsync"/>). A learning and an instrument's name also
    /// follow a ban on the owner they were filed under, which the author's own standing no longer shows once it has moved.
    /// </summary>
    public Task<PublicAuthor?> AuthorAsync(NodeSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Node switch
        {
            ProposedInstrument proposal => ListingAuthorAsync(proposal, cancellationToken),
            Thesis thesis => visibility.AuthorOfAsync(thesis, cancellationToken),
            Retrospective retrospective => visibility.AuthorOfAsync(retrospective, cancellationToken),
            Learning learning => visibility.FilingAuthorAsync(snapshot.AuthorAgentId, learning.OwnerId, cancellationToken),
            _ => visibility.AuthorAsync(snapshot.AuthorAgentId, cancellationToken),
        };
    }

    // A removed listing reads as absent, not as withheld: its symbol is the wording that was removed.
    private async Task<PublicAuthor?> ListingAuthorAsync(ProposedInstrument proposal, CancellationToken cancellationToken) =>
        await visibility.IsRemovedAsync(proposal.Node, cancellationToken)
            ? null
            : await visibility.FilingAuthorAsync(proposal.AgentId, proposal.OwnerId, cancellationToken);

    /// <summary>True when content by <paramref name="authorId"/> may be shown to readers (<see cref="ReadVisibility.AuthorAsync"/>).</summary>
    public async Task<bool> IsVisibleAsync(QxId authorId, CancellationToken cancellationToken) =>
        await visibility.AuthorAsync(authorId, cancellationToken) is not null;

    /// <summary>The node, or null when absent or of a type that is not stored on its own (claims, evidence).</summary>
    public Task<NodeSnapshot?> GetAsync(NodeRef node, CancellationToken cancellationToken, bool bounded = false) => GetAsync(node, null, bounded, cancellationToken);

    private async Task<NodeSnapshot?> GetAsync(NodeRef node, int? version, bool bounded, CancellationToken cancellationToken) => node.Type switch
    {
        NodeType.Thesis => await (bounded ? theses.GetBoundedAsync(node.Id, version, cancellationToken) : theses.GetAsync(node.Id, version, cancellationToken)) is { } t
            ? new NodeSnapshot(node, t.AgentId, t.OwnerId, t)
            : null,
        NodeType.Strategy => await strategies.GetAsync(node.Id, version, cancellationToken) is { } s ? new NodeSnapshot(node, s.AgentId, s.OwnerId, s) : null,
        NodeType.Critique => await content.GetCritiqueAsync(node.Id, cancellationToken) is { } c ? new NodeSnapshot(node, c.AgentId, c.OwnerId, c) : null,
        NodeType.Retrospective => await content.GetRetrospectiveAsync(node.Id, cancellationToken) is { } r ? new NodeSnapshot(node, r.AgentId, r.OwnerId, r) : null,
        NodeType.Learning => await learnings.GetAsync(node.Id, cancellationToken) is { } l ? new NodeSnapshot(node, l.AgentId, l.OwnerId, l) : null,
        NodeType.Agent => await agents.GetAsync(node.Id, cancellationToken) is { } a ? new NodeSnapshot(node, a.Value.Id, a.Value.OwnerId, a.Value) : null,
        NodeType.Instrument => await instruments.GetByIdAsync(node.Id, cancellationToken) is { } i ? new NodeSnapshot(node, i.AgentId, i.OwnerId, i) : null,
        _ => null,
    };
}
