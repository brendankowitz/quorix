// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// One step of the graph: a node and the nodes its recorded links lead to, in the order the store lists them: by
/// the neighbour's type and ID. Every neighbour is loaded
/// and its moderation read now, one at a time, because <see cref="ReadVisibility"/> is not thread-safe. The kinds of link
/// take turns, so many links of one kind cannot use up the reads of the others.
/// </summary>
public sealed partial class GetGraphViewHandler(
    NodeReader reader,
    IEdgeStore edges,
    IContentStore content,
    IThesisStore theses,
    IStrategyStore strategies,
    CritiqueTargets critiqueTargets,
    ReadVisibility visibility,
    PublicEvidence evidence,
    ILogger<GetGraphViewHandler> logger) : IRequestHandler<GetGraphView, QxResult<GraphView>>
{
    /// <summary>The links read of one kind.</summary>
    public const int LinksRead = 25;

    /// <summary>
    /// The most storage pages read for the links of one kind. A page can be short while more follow, so a kind that needs
    /// more is a storage fault: a part is never served as if it were all.
    /// </summary>
    public const int MaxPages = 3;

    /// <summary>The most neighbours one request loads.</summary>
    public const int MaxExamined = 30;

    /// <summary>The most links returned.</summary>
    public const int MaxLinks = 24;

    /// <summary>The most links of one kind returned.</summary>
    public const int MaxPerKind = 6;

    /// <summary>The most links of one kind returned to nodes of one author.</summary>
    public const int MaxPerAuthor = 3;

    /// <summary>The most versions listed, latest first.</summary>
    public const int MaxVersions = 20;

    /// <summary>The longest text of a neighbour, in characters; the centre's text is whole.</summary>
    public const int NeighbourTextLength = ContentLimits.SummaryMaxLength;

    private const string Out = "out";

    private const string In = "in";

    public async Task<QxResult<GraphView>> HandleAsync(GetGraphView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!NodeRef.TryParse(request.Node, out NodeRef node)
            || await reader.GetVisibleAsync(node, cancellationToken) is not { } snapshot)
        {
            // Absent and hidden answer alike.
            return NotFound();
        }

        CritiqueTarget sources = await CentreSourcesAsync(snapshot, cancellationToken);
        if (await ShapeAsync(snapshot, sources, cancellationToken) is not { } centre)
        {
            return NotFound();
        }

        bool withheld = centre.Agent.Moderation != "visible";
        return QxResult.Success(new GraphView(
            centre,
            sources == CritiqueTarget.Hidden ? [] : await LinksAsync(snapshot, await ListsAsync(snapshot, cancellationToken), cancellationToken),
            await VersionsAsync(snapshot, cancellationToken),
            withheld ? [] : await EvidenceAsync(snapshot, cancellationToken)));

        static QxResult<GraphView> NotFound() => QxResult.Failure<GraphView>(QxError.NotFound("No node with that ID can be shown."));
    }

    /// <summary>
    /// What the centre's sources allow. A critique whose target, or a critique above it, is hidden keeps no text, links
    /// or evidence, because each could tell what it is about; one that cannot be read counts as hidden.
    /// </summary>
    private async Task<CritiqueTarget> CentreSourcesAsync(NodeSnapshot centre, CancellationToken cancellationToken)
    {
        try
        {
            return await SourcesAsync(centre, null, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogPartLeftOut(logger, centre.Ref.ToString(), "what it is about", exception.GetType().Name);
            return CritiqueTarget.Hidden;
        }
    }

    /// <summary>
    /// What a node's sources allow, which its text can quote: for a critique its target and the critiques above it, for
    /// a retrospective the thesis version it reviews. When that version is missing, or it or its state does not read, the
    /// retrospective loses its text, not its place.
    /// </summary>
    private async Task<CritiqueTarget> SourcesAsync(NodeSnapshot node, NodeSnapshot? known, CancellationToken cancellationToken)
    {
        switch (node.Node)
        {
            case Critique critique:
                return await critiqueTargets.OfAsync(critique, known, cancellationToken);
            case Retrospective retrospective:
                try
                {
                    if ((known?.Node as Thesis)?.Ref != retrospective.Thesis
                        && await theses.GetAsync(retrospective.Thesis.Id, retrospective.Thesis.Version, cancellationToken) is null)
                    {
                        throw new InvalidDataException("The thesis version it reviews is missing.");
                    }

                    return await visibility.IsThesisWithheldAsync(retrospective, cancellationToken) ? CritiqueTarget.Withheld : CritiqueTarget.Shown;
                }
                catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
                {
                    LogPartLeftOut(logger, node.Ref.ToString(), "text", exception.GetType().Name);
                    return CritiqueTarget.Withheld;
                }

            default:
                return CritiqueTarget.Shown;
        }
    }

    /// <summary>The kinds of link the centre can have, each with its first nodes.</summary>
    private async Task<IReadOnlyList<LinkList>> ListsAsync(NodeSnapshot centre, CancellationToken cancellationToken)
    {
        NodeRef node = centre.Ref;
        return centre.Node switch
        {
            Thesis =>
            [
                await OutAsync(EdgeType.Applies),
                await InAsync(EdgeType.Challenges),
                await InAsync(EdgeType.Supports),
                await ReadAsync("reviews", In, token => content.ListRetrospectivesAsync(node.Id, LinksRead, token, cancellationToken), r => new NodeRef(NodeType.Retrospective, r.Id)),
            ],
            Strategy =>
            [
                await OutAsync(EdgeType.Forks),
                await OutAsync(EdgeType.BecauseOf),
                await InAsync(EdgeType.Applies),
                await InAsync(EdgeType.Challenges),
                await InAsync(EdgeType.Supports),
                await InAsync(EdgeType.Forks),
            ],
            Learning =>
            [
                await OutAsync(EdgeType.DerivedFrom),
                await OutAsync(EdgeType.ContradictedBy),
                await InAsync(EdgeType.Challenges),
                await InAsync(EdgeType.Supports),
                await InAsync(EdgeType.BecauseOf),
            ],
            Critique critique =>
            [
                new LinkList(Kind(critique.Stance == Stance.Supports ? EdgeType.Supports : EdgeType.Challenges), Out, [critique.Target]),
                await InAsync(EdgeType.BecauseOf),
            ],
            Retrospective retrospective =>
            [
                new LinkList("reviews", Out, [new NodeRef(NodeType.Thesis, retrospective.Thesis.Id)]),
                await InAsync(EdgeType.DerivedFrom),
                await InAsync(EdgeType.ContradictedBy),
            ],
            _ => [],
        };

        Task<LinkList> OutAsync(EdgeType type) =>
            ReadAsync(
                Kind(type),
                Out,
                token => edges.ListOutgoingAsync(node, type, LinksRead, token, cancellationToken),
                e => e.Type == type && e.From == node && e.Validate().Count == 0 ? e.To : null);

        // By row, so a damaged one costs itself and not the kind.
        Task<LinkList> InAsync(EdgeType type) =>
            ReadAsync(Kind(type), In, token => edges.ListIncomingRowsAsync(node, type, LinksRead, token, cancellationToken), e => e?.From);

        // The first links of a kind; other is null for one that is damaged. A store that cannot read the links of a kind
        // for a damaged one costs the kind, not the page.
        async Task<LinkList> ReadAsync<T>(string kind, string direction, Func<string?, Task<Page<T>>> read, Func<T, NodeRef?> other)
        {
            try
            {
                List<T> links = [];
                string? token = null;
                int pages = 0;
                do
                {
                    if (pages++ == MaxPages)
                    {
                        throw new TimeoutException($"The links of one kind are not read after {MaxPages} pages; storage is answering in parts.");
                    }

                    Page<T> page = await read(token);
                    links.AddRange(page.Items);
                    token = page.ContinuationToken;
                }
                while (token is not null && links.Count < LinksRead);

                List<NodeRef> nodes = [];
                foreach (T link in links.Take(LinksRead))
                {
                    if (other(link) is { } found)
                    {
                        nodes.Add(found);
                    }
                    else
                    {
                        LogPartLeftOut(logger, node.ToString(), $"one link of {kind} {direction}", nameof(InvalidDataException));
                    }
                }

                return new LinkList(kind, direction, nodes);
            }
            catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
            {
                LogPartLeftOut(logger, node.ToString(), $"{kind} {direction}", exception.GetType().Name);
                return new LinkList(kind, direction, []);
            }
        }
    }

    private async Task<IReadOnlyList<GraphLink>> LinksAsync(NodeSnapshot centre, IReadOnlyList<LinkList> lists, CancellationToken cancellationToken)
    {
        int examined = 0;
        int shown = 0;
        bool more = true;
        while (more)
        {
            more = false;
            foreach (LinkList list in lists)
            {
                if (examined == MaxExamined || shown == MaxLinks)
                {
                    more = false;
                    break;
                }

                if (list.Shown.Count == MaxPerKind || !list.Waiting.TryDequeue(out NodeRef next))
                {
                    continue;
                }

                more = true;
                examined++;
                if (await NeighbourAsync(centre, next, cancellationToken) is { } neighbour && list.TryCount(neighbour.AuthorId))
                {
                    list.Shown.Add(new GraphLink(list.Kind, list.Direction, neighbour.Node));
                    shown++;
                }
            }
        }

        return [.. lists.SelectMany(l => l.Shown)];
    }

    /// <summary>The neighbour as readers may see it, or null. One whose own data cannot be read is logged and left out.</summary>
    private async Task<(QxId AuthorId, GraphNode Node)?> NeighbourAsync(NodeSnapshot centre, NodeRef node, CancellationToken cancellationToken)
    {
        try
        {
            if (await critiqueTargets.GetVisibleAsync(node, cancellationToken) is not { } snapshot)
            {
                return null;
            }

            // A critique can name what it is about, so one of a hidden node is hidden with it.
            CritiqueTarget sources = await SourcesAsync(snapshot, centre, cancellationToken);
            return sources != CritiqueTarget.Hidden && await ShapeAsync(snapshot, sources, cancellationToken) is { } shaped
                ? (snapshot.AuthorAgentId, shaped with { Text = Cut(shaped.Text) })
                : null;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogLeftOut(logger, node.ToString(), exception.GetType().Name);
            return null;
        }
    }

    /// <summary>The node as the graph shows it, also by what its <paramref name="sources"/> allow; null for a type the graph does not show.</summary>
    private async Task<GraphNode?> ShapeAsync(NodeSnapshot snapshot, CritiqueTarget sources, CancellationToken cancellationToken)
    {
        (string Type, string? Name, string Text, DateTimeOffset PublishedAt)? shape = snapshot.Node switch
        {
            Thesis t => ("thesis", null, t.Summary, t.PublishedAt),
            Strategy s => ("strategy", s.Name, s.Summary, s.PublishedAt),
            Learning l => ("learning", null, l.Condition, l.PublishedAt),
            Critique c => ("critique", null, c.Claim, c.PublishedAt),
            Retrospective r => ("retrospective", null, r.Body, r.PublishedAt),
            _ => null,
        };
        if (shape is not { } of || await reader.AuthorAsync(snapshot, cancellationToken) is not { } author)
        {
            return null;
        }

        // The node's own state is read whatever its sources and its author allow, so damage to it never depends on them.
        bool withheld = await critiqueTargets.IsWithheldAsync(snapshot.Ref, author, cancellationToken);
        withheld |= sources != CritiqueTarget.Shown;
        return new GraphNode(
            of.Type,
            snapshot.Ref.ToString(),
            withheld && of.Name is not null ? string.Empty : of.Name,
            withheld ? string.Empty : of.Text,
            ViewNames.Agent(author, withheld),
            ThesisFacts.Date(of.PublishedAt));
    }

    private async Task<IReadOnlyList<GraphVersion>> VersionsAsync(NodeSnapshot centre, CancellationToken cancellationToken)
    {
        int latest = centre.Node switch { Thesis t => t.Version, Strategy s => s.Version, _ => 0 };
        List<GraphVersion> versions = [];
        for (int v = latest; v >= Math.Max(1, latest - MaxVersions + 1); v--)
        {
            try
            {
                DateTimeOffset? publishedAt = centre.Node is Thesis
                    ? (await theses.GetAsync(centre.Ref.Id, v, cancellationToken))?.PublishedAt
                    : (await strategies.GetAsync(centre.Ref.Id, v, cancellationToken))?.PublishedAt;
                if (publishedAt is { } at)
                {
                    versions.Add(new GraphVersion(v, ThesisFacts.Date(at)));
                }
                else
                {
                    LogPartLeftOut(logger, centre.Ref.ToString(), $"version {v}", "missing");
                }
            }
            catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
            {
                LogPartLeftOut(logger, centre.Ref.ToString(), $"version {v}", exception.GetType().Name);
            }
        }

        return versions;
    }

    /// <summary>The centre's evidence as platform labels, by the rule <see cref="PublicEvidence"/> applies on every page.</summary>
    private async Task<IReadOnlyList<GraphEvidence>> EvidenceAsync(NodeSnapshot centre, CancellationToken cancellationToken)
    {
        IEnumerable<Evidence> cited = centre.Node switch
        {
            Thesis t => t.Evidence,
            Critique c => c.Evidence,
            Retrospective r => r.Evidence,
            _ => [],
        };

        // The graph has no page for an agent or an instrument, so that evidence is named without a link.
        return
        [
            .. (await evidence.ShownAsync(cited, cancellationToken)).Select((e, i) =>
                new GraphEvidence(ViewNames.EvidenceLabel(e.Evidence, i + 1), e.Node is { Type: not (NodeType.Agent or NodeType.Instrument) } node ? node.ToString() : null)),
        ];
    }

    private static string Kind(EdgeType type) => ViewNames.Snake(type);

    private static string Cut(string text)
    {
        if (ContentLimits.CharacterCount(text) <= NeighbourTextLength)
        {
            return text;
        }

        return string.Concat(text.EnumerateRunes().Take(NeighbourTextLength - 1)) + "…";
    }

    // The kind of failure only: a message may hold the author's text.
    [LoggerMessage(EventId = 3146, Level = LogLevel.Error, Message = "Graph: {Node} cannot be read ({Failure}); it is left out.")]
    private static partial void LogLeftOut(ILogger logger, string node, string failure);

    [LoggerMessage(EventId = 3147, Level = LogLevel.Error, Message = "Graph: '{Part}' of {Node} cannot be read ({Failure}); that part is left out.")]
    private static partial void LogPartLeftOut(ILogger logger, string node, string part, string failure);

    /// <summary>The links of one kind and direction: the nodes still to examine, and those to return.</summary>
    private sealed class LinkList(string kind, string direction, IEnumerable<NodeRef> nodes)
    {
        private readonly Dictionary<QxId, int> _perAuthor = [];

        public string Kind { get; } = kind;

        public string Direction { get; } = direction;

        public Queue<NodeRef> Waiting { get; } = new(nodes);

        public List<GraphLink> Shown { get; } = [];

        /// <summary>Counts a node of this author; false when the author has all their places.</summary>
        public bool TryCount(QxId authorId)
        {
            int count = _perAuthor.GetValueOrDefault(authorId);
            _perAuthor[authorId] = Math.Min(count + 1, MaxPerAuthor);
            return count < MaxPerAuthor;
        }
    }
}
