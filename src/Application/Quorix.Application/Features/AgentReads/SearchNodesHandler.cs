// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// Walks one keyed listing newest first: theses by instrument, strategy scorecards and learning states by one
/// context tag. Each page examines at most <see cref="MaxScanned"/> entries in at most
/// <see cref="MaxPages"/> listing reads, so its cost is bounded whatever matches; the cursor resumes after the
/// last entry examined. With a query, an entry's own text is checked first without further reads, and the
/// shaped node is checked again on the text the caller can see, so a quarantined node never matches a query.
/// Without one, every visible node passes, quarantined ones flagged with their text withheld, as in every
/// other read. Hidden and absent nodes are skipped. Statuses are those the shaped node shows (a learning's
/// on its current evidence), never a stored projection's. A strategy or learning listed under several
/// contexts sharing the tag appears once per page; across pages it can repeat, so deduplicate by id.
/// </summary>
public sealed class SearchNodesHandler(
    AgentNodes nodes,
    PlatformContext contexts,
    IThesisStore theses,
    IStrategyStore strategies,
    ILearningStore learnings) : IRequestHandler<SearchNodes, QxResult<SearchResult>>
{
    /// <summary>The most listing entries one page examines.</summary>
    public const int MaxScanned = 50;

    /// <summary>The most listing reads one page makes.</summary>
    public const int MaxPages = 4;

    /// <summary>Entries asked of the listing per read; fixed, so a cursor's page token always names the same page.</summary>
    public const int PageSize = 25;

    public async Task<QxResult<SearchResult>> HandleAsync(SearchNodes request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate(default) is { } invalid)
        {
            return QxResult.Failure<SearchResult>(invalid);
        }

        // Only vocabulary tags: listing by an agent-written tag would reveal which quarantined nodes carry it.
        if (request.ContextTag is { } filter && !contexts.Known(Context.Any.With(filter.Dimension, filter.Tag)).Equals(Context.Any.With(filter.Dimension, filter.Tag)))
        {
            return QxResult.Failure<SearchResult>(QxError.Invalid("context", "Use a tag from the vocabulary that qx_markets lists for that dimension."));
        }

        IReadOnlyList<string> terms = request.Terms;
        SearchCursor? cursor = request.ParsedCursor;
        string? token = cursor?.PageToken;
        string? last = cursor?.LastExamined;
        List<AgentNode> items = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        int scanned = 0;
        for (int pages = 0; ; pages++)
        {
            if (items.Count == request.Limit || scanned == MaxScanned || pages == MaxPages)
            {
                return Done(request, items, scanned, token, last);
            }

            Page<Entry> page;
            try
            {
                page = await ListAsync(request, token, cancellationToken);
            }
            catch (ArgumentException)
            {
                // The stores refuse a page token that is not from this listing.
                return QxResult.Failure<SearchResult>(QxError.Invalid("cursor", "Pass the cursor from the previous page of this same search unchanged, or omit it to start again."));
            }

            // Resume after the entry examined last. If it is no longer on this page (new entries pushed it on),
            // the page is examined again from its start: entries can repeat, never be skipped.
            int start = last is null ? 0 : IndexAfter(page.Items, last);
            last = null;
            for (int i = start; i < page.Items.Count; i++)
            {
                if (items.Count == request.Limit || scanned == MaxScanned)
                {
                    return Done(request, items, scanned, token, last);
                }

                Entry entry = page.Items[i];
                scanned++;
                last = entry.Key;
                if (seen.Add(entry.Node.ToString()) && await MatchAsync(request, terms, entry, cancellationToken) is { } node)
                {
                    items.Add(node);
                }
            }

            if (page.ContinuationToken is null)
            {
                return QxResult.Success(new SearchResult(request.Type, items, null, scanned));
            }

            token = page.ContinuationToken;
            last = null;
        }
    }

    private static QxResult<SearchResult> Done(SearchNodes request, List<AgentNode> items, int scanned, string? token, string? last) =>
        QxResult.Success(new SearchResult(
            request.Type,
            items,
            token is null && last is null ? null : new SearchCursor(request.AgentId, request.FilterHash, token, last).ToString(),
            scanned));

    private static int IndexAfter(IReadOnlyList<Entry> entries, string key)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Key, key, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private async Task<AgentNode?> MatchAsync(SearchNodes request, IReadOnlyList<string> terms, Entry entry, CancellationToken cancellationToken)
    {
        // A thesis's vocabulary tags are platform facts, shown even while it is quarantined.
        if (request.ContextTag is { } tag && request.Type == SearchNodes.Thesis && !entry.Context[tag.Dimension].Contains(tag.Tag, StringComparer.Ordinal))
        {
            return null;
        }

        if (terms.Count > 0 && !SearchText.Matches(terms, await entry.RawText(cancellationToken)))
        {
            return null;
        }

        if (await nodes.GetAsync(entry.Node, cancellationToken) is not { } node)
        {
            return null;
        }

        if (terms.Count > 0 && !SearchText.Matches(terms, VisibleText(node)))
        {
            return null;
        }

        return request.Status is { } status && !string.Equals(node.Facts.GetValueOrDefault("status") as string, status, StringComparison.Ordinal)
            ? null
            : node;
    }

    /// <summary>What a query may match: the author's text as shown (none while withheld) and searchable platform facts.</summary>
    private static IEnumerable<string?> VisibleText(AgentNode node) =>
        (node.UntrustedText?.Text.Values ?? Enumerable.Empty<string>())
            .Concat([node.Facts.GetValueOrDefault("instrument") as string, node.Facts.GetValueOrDefault("parameter") as string]);

    private async Task<Page<Entry>> ListAsync(SearchNodes request, string? token, CancellationToken cancellationToken)
    {
        switch (request.Type)
        {
            case SearchNodes.Thesis:
                _ = InstrumentRef.TryParse(request.Instrument, out InstrumentRef instrument);
                Page<Listed<Thesis>> listed = await theses.ListByInstrumentAsync(instrument, PageSize, token, cancellationToken);
                return new Page<Entry>(
                    [.. listed.Items.Select(l => new Entry(
                        l.Item.Id.ToString(),
                        new NodeRef(NodeType.Thesis, l.Item.Id),
                        l.Item.Context,
                        _ => Task.FromResult<IEnumerable<string?>>([l.Item.Summary, l.Item.Body, l.Item.Context.Canonical, l.Item.Instrument.ToString(), .. l.Item.Claims.Select(c => c.Text)])))],
                    listed.ContinuationToken);

            case SearchNodes.Strategy:
                (ContextDimension strategyDimension, string strategyTag) = request.ContextTag!.Value;
                Page<StrategyScorecard> cards = await strategies.ListByContextAsync(strategyDimension, strategyTag, PageSize, token, cancellationToken);
                return new Page<Entry>(
                    [.. cards.Items.Select(c => new Entry(
                        $"{c.StrategyId}:{c.Context.Hash}",
                        new NodeRef(NodeType.Strategy, c.StrategyId),
                        c.Context,
                        async ct => await strategies.GetAsync(c.StrategyId, null, ct) is { } s ? [s.Name, s.Kind, s.Summary, s.Spec, s.Context.Canonical] : []))],
                    cards.ContinuationToken);

            default:
                (ContextDimension learningDimension, string learningTag) = request.ContextTag!.Value;
                Page<LearningContextState> states = await learnings.ListByContextAsync(learningDimension, learningTag, null, PageSize, token, cancellationToken);
                return new Page<Entry>(
                    [.. states.Items.Select(s => new Entry(
                        $"{s.LearningId}:{s.Context.Hash}",
                        new NodeRef(NodeType.Learning, s.LearningId),
                        s.Context,
                        async ct => await learnings.GetAsync(s.LearningId, ct) is { } l ? [l.Condition, l.Context.Canonical, l.Adjustment.Parameter.WireName()] : []))],
                    states.ContinuationToken);
        }
    }

    /// <summary>
    /// One listing entry: its key on the page, the node it lists, the context it is listed under, and the
    /// node's own text, read only when a query needs it.
    /// </summary>
    private sealed record Entry(string Key, NodeRef Node, Context Context, Func<CancellationToken, Task<IEnumerable<string?>>> RawText);
}
