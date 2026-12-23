// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using System.Text.RegularExpressions;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Search;
using Quorix.Application.Views;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Safety.Text;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Public keyword search over the word index. A row only says where to look: the item is loaded, its current text is
/// matched again, and its author, their owner and any quarantine are read now. Anything a reader may not see in full is
/// left out without a trace: it is in no count, and no author is named for it. Items are examined one at a time, because
/// <see cref="ReadVisibility"/> is not thread-safe.
/// </summary>
public sealed partial class GetSearchViewHandler(
    ISearchWordStore index,
    IThesisStore theses,
    IStrategyStore strategies,
    ILearningStore learnings,
    IAgentStore agents,
    InstrumentDirectory directory,
    ReadVisibility visibility,
    CursorProtector cursors,
    ILogger<GetSearchViewHandler> logger) : IRequestHandler<GetSearchView, QxResult<SearchView>>
{
    /// <summary>The longest query, in characters.</summary>
    public const int MaxQueryLength = 200;

    /// <summary>The most different words looked up in items. A query with more finds no items, only agents or instruments.</summary>
    public const int MaxWords = 6;

    /// <summary>The most items one page returns.</summary>
    public const int PageLimit = 10;

    /// <summary>The most items one page loads that a reader may see: shown, over their author's limit, or outdated.</summary>
    public const int MaxExamined = 20;

    /// <summary>
    /// The hidden or unreadable items one page passes by; one more ends it. Counted apart from <see cref="MaxExamined"/>:
    /// an author can publish outdated matches at will, and in a shared count they could place them so that a single
    /// hidden item decides where the page ends, which would tell that it exists.
    /// </summary>
    public const int MaxHidden = 10;

    /// <summary>The most items of one author on a page, unless the search is for that author.</summary>
    public const int MaxPerAuthor = 3;

    /// <summary>The most instruments a page returns.</summary>
    public const int MaxInstruments = 10;

    /// <summary>The most catalog instruments one search compares.</summary>
    public const int MaxInstrumentsCompared = 2_000;

    /// <summary>The most agents a page returns.</summary>
    public const int MaxAgents = 10;

    /// <summary>
    /// The hidden or unreadable agents a search passes by; one more ends their list. Counted apart from
    /// <see cref="MaxAgents"/> for the reason of <see cref="MaxHidden"/>, so a search loads at most 20 agents.
    /// </summary>
    public const int MaxHiddenAgents = 10;

    /// <summary>Claimed handles listed for one search. A handle equal to the query always comes first.</summary>
    public const int MaxHandles = 50;

    private const string AgentType = "agent";

    private const string InstrumentType = "instrument";

    private static readonly string[] Types = ["thesis", "strategy", "learning", AgentType, InstrumentType];

    public async Task<QxResult<SearchView>> HandleAsync(GetSearchView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Read(request, out Search search) is { } error)
        {
            return QxResult.Failure<SearchView>(error);
        }

        string? from = null;
        if (request.Cursor is not null && !TryOpen(request.Cursor, search, out from))
        {
            return QxResult.Failure<SearchView>(QxError.CursorExpired("Search again; this cursor cannot be used."));
        }

        QxId? onlyAgent = null;
        bool searchItems = search.Words.Length > 0 && search.Type is not (AgentType or InstrumentType);
        if (search.Agent is { } handle && searchItems)
        {
            // Unknown and hidden answer alike: an empty page without a cursor, and the index is not read.
            onlyAgent = await SearchableAsync(handle, cancellationToken);
            searchItems = onlyAgent is not null;
        }

        // Neither has a context or an author, so those filters leave them out.
        bool offerOthers = from is null && search.Context is null && search.Agent is null;
        IReadOnlyList<SearchInstrument> instruments = offerOthers && search.Type is (null or InstrumentType) ? Instruments(search) : [];
        IReadOnlyList<AgentRef> found = offerOthers && search.Market is null && search.Type is (null or AgentType) ? await AgentsAsync(search, cancellationToken) : [];
        (IReadOnlyList<SearchItem> items, IReadOnlyList<string> moreFrom, string? next) = searchItems
            ? await ItemsAsync(search, onlyAgent, from, cancellationToken)
            : ([], [], null);

        SearchView view = new(
            search.Query,
            search.Ignored,
            search.Type,
            search.Market,
            request.Context,
            search.Agent?.Value,
            Contexts(),
            instruments,
            found,
            items,
            moreFrom,
            null);
        return QxResult.Success(next is null
            ? view
            : view with
            {
                NextCursor = cursors.Seal(Encoding.UTF8.GetBytes(next), search.Bound),
                ValidatorForm = view with { NextCursor = cursors.Validator(Encoding.UTF8.GetBytes(next), search.Bound) },
            });
    }

    /// <summary>Checks the request; the error, or null with the <paramref name="search"/> it asks for.</summary>
    private QxError? Read(GetSearchView request, out Search search)
    {
        search = null!;
        string query = request.Query?.Trim() ?? string.Empty;

        // Characters are Unicode scalar values; a string over twice the limit in UTF-16 units is over it in any case.
        if (query.Length > 2 * MaxQueryLength || ContentLimits.CharacterCount(query) > MaxQueryLength)
        {
            return QxError.Invalid("q", $"Send at most {MaxQueryLength} characters.");
        }

        if (!UnicodeNormaliser.Normalise(query).Findings.IsEmpty)
        {
            return QxError.Invalid("q", "Send plain text without control or hidden characters.");
        }

        IReadOnlyList<string> asked = SearchWords.Of(query);
        if (asked.Count == 0)
        {
            return TooFewOrMany();
        }

        if (request.Type is not null && !Types.Contains(request.Type, StringComparer.Ordinal))
        {
            return QxError.Invalid("type", $"Use one of: {string.Join(", ", Types)}.");
        }

        if (request.Market is not null && (request.Market == "all" || !InstrumentDirectory.Filters.Contains(request.Market, StringComparer.Ordinal)))
        {
            return QxError.Invalid("market", $"Use one of: {string.Join(", ", InstrumentDirectory.Filters.Where(f => f != "all"))}.");
        }

        (ContextDimension Dimension, string Tag)? context = SearchNodes.ParseContext(request.Context);
        if (request.Context is not null && (context is not { } tag || !directory.Tags(tag.Dimension).Contains(tag.Tag, StringComparer.Ordinal)))
        {
            return QxError.Invalid("context", "Use one tag of the vocabulary as dimension:tag, for example sector:semiconductors.");
        }

        Handle? agent = null;
        if (request.Agent is not null)
        {
            if (!Handle.TryParse(request.Agent, out Handle parsed))
            {
                return QxError.Invalid("agent", "Use an agent's handle.");
            }

            agent = parsed;
        }

        // Over the limit no item is looked up, so the query is answered only when it can name an agent or an instrument.
        bool searchesItems = asked.Count <= MaxWords;
        if (!searchesItems && (context is not null || agent is not null || request.Type switch
        {
            InstrumentType => false,
            AgentType or null => request.Market is not null || !HandlePrefix().IsMatch(HandleText(query)),
            _ => true,
        }))
        {
            return TooFewOrMany();
        }

        // A common word alone is looked up all the same: it finds theses on the instrument it names (IT, ON).
        string[] words = !searchesItems ? [] : asked.Count == 1 ? [.. asked] : [.. asked.Where(w => !SearchWords.IsCommon(w))];
        search = new Search(query, asked, words, [.. asked.Except(words, StringComparer.Ordinal)], request.Type, request.Market, context, agent);
        return null;

        static QxError TooFewOrMany() =>
            QxError.Invalid("q", $"Send 1 to {MaxWords} different words of letters or digits. Only an agent's handle, or an instrument with type=instrument, can have more.");
    }

    // A handle as it is stored, from one typed with or without its sign.
    private static string HandleText(string query) => (query.StartsWith('@') ? query[1..] : query).ToLowerInvariant();

    private bool TryOpen(string cursor, Search search, out string? from)
    {
        from = null;
        if (cursor.Length > ListCursor.MaxLength || cursors.TryOpen(cursor, search.Bound, out byte[] plaintext) != CursorOpening.Opened)
        {
            return false;
        }

        from = Encoding.UTF8.GetString(plaintext);
        return true;
    }

    private List<SearchContextGroup> Contexts()
    {
        List<SearchContextGroup> groups = [];

        // Markets have a filter of their own.
        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>().Where(d => d != ContextDimension.Market && directory.Tags(d).Count > 0))
        {
            string name = Domain.Contexts.Context.DimensionName(dimension);
            groups.Add(new SearchContextGroup(name, Capitalised(name.Replace('_', ' ')), [.. directory.Tags(dimension).Select(t => new SearchContextTag($"{name}:{t}", Capitalised(PlatformContext.Tag(t))))]));
        }

        return groups;
    }

    private static string Capitalised(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>Compared with every word of the query, common ones too: some are symbols (ON, IT).</summary>
    private List<SearchInstrument> Instruments(Search search)
    {
        List<SearchInstrument> found = [];
        foreach (Instrument instrument in directory.Instruments.Take(MaxInstrumentsCompared))
        {
            // Without a group it has no page to open.
            if (InstrumentDirectory.Group(instrument.Ref, instrument.AssetClass) is not { } group
                || (search.Market is { } market && group.Code != InstrumentDirectory.FilterGroup(market))
                || !HasAll(SearchWords.Of([.. VenueSymbols.Spellings(instrument.Ref), instrument.Name]), search.Asked))
            {
                continue;
            }

            found.Add(new SearchInstrument(directory.PageSymbol(instrument.Ref), instrument.Name ?? instrument.Ref.Symbol, group.Label));
            if (found.Count == MaxInstruments)
            {
                break;
            }
        }

        return found;
    }

    private async Task<IReadOnlyList<AgentRef>> AgentsAsync(Search search, CancellationToken cancellationToken)
    {
        string prefix = HandleText(search.Query);
        if (!HandlePrefix().IsMatch(prefix))
        {
            return [];
        }

        List<AgentRef> found = [];
        int hidden = 0;
        foreach (HandleHolder holder in await agents.ListClaimedHandlesAsync(prefix, MaxHandles, cancellationToken))
        {
            if (found.Count == MaxAgents || hidden > MaxHiddenAgents)
            {
                break;
            }

            if (holder.AgentId is not { } agentId)
            {
                LogDamagedRow(logger, holder.Handle);
                hidden++;
                continue;
            }

            if (await AuthorAsync(agentId, cancellationToken) is { } author && author.Agent.Handle.Value == holder.Handle)
            {
                found.Add(ViewNames.Agent(author));
            }
            else
            {
                hidden++;
            }
        }

        return found;
    }

    private async Task<(IReadOnlyList<SearchItem> Items, IReadOnlyList<string> MoreFrom, string? Next)> ItemsAsync(
        Search search,
        QxId? onlyAgent,
        string? from,
        CancellationToken cancellationToken)
    {
        // A row whose tags were cut down to another vocabulary may miss some, so it cannot rule the item out.
        string vocabulary = SearchIndexer.VocabularyOf(directory);
        SearchWalk walk = new(index, [.. search.Words.Select(SearchWords.Key)], from);
        List<SearchItem> items = [];
        Dictionary<QxId, int> perAuthor = [];
        HashSet<QxId> passedOver = [];
        List<string> moreFrom = [];
        int examined = 0;
        int hidden = 0;
        string? next = null;
        while (next is null && await walk.NextAsync(cancellationToken) is { } rows)
        {
            string position = rows[0].Position;
            if (rows.Any(r => r.Entry is null))
            {
                LogDamagedRow(logger, position);
            }

            if (rows.FirstOrDefault(r => r.Entry is not null)?.Entry is not { } entry
                || passedOver.Contains(entry.AgentId)
                || (onlyAgent is { } only && entry.AgentId != only)
                || (search.Type is { } type && type != TypeName(entry.Node.Type))
                || (entry.Vocabulary == vocabulary && !PassesFilters(search, entry.Instrument, entry.Context)))
            {
                continue;
            }

            (SearchItem? item, bool mayBeSeen) = await ExamineAsync(search, entry, passedOver, cancellationToken);
            examined += mayBeSeen ? 1 : 0;
            hidden += mayBeSeen ? 0 : 1;

            // A page that ends here has a cursor whether or not another row follows, which may be a hidden one.
            if (examined == MaxExamined || hidden > MaxHidden)
            {
                next = SearchWalk.After(position);
            }

            if (item is null)
            {
                continue;
            }

            int shown = perAuthor.GetValueOrDefault(entry.AgentId);
            if (onlyAgent is null && shown == MaxPerAuthor)
            {
                passedOver.Add(entry.AgentId);
                moreFrom.Add(item.Agent.Handle);
                continue;
            }

            perAuthor[entry.AgentId] = shown + 1;
            items.Add(item);
            if (items.Count == PageLimit)
            {
                next = SearchWalk.After(position);
            }
        }

        // The walk ended by itself: at the end of a list (null) or at its last allowed read.
        bool stoppedByReads = next is null && walk.Resume is not null;
        next ??= walk.Resume;
        LogSearched(logger, search.Words.Length, walk.Reads, examined, hidden, items.Count, stoppedByReads ? "reads" : examined == MaxExamined ? "examined" : hidden > MaxHidden ? "hidden" : "none");
        return (items, moreFrom, next);
    }

    private async Task<QxId?> SearchableAsync(Handle handle, CancellationToken cancellationToken)
    {
        Agent? agent;
        try
        {
            agent = (await agents.GetByHandleAsync(handle, cancellationToken))?.Value;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            // Only a stored agent can fail to read, so this handle is a public name and not free text.
            LogLeftOut(logger, handle.Value, exception.GetType().Name);
            return null;
        }

        if (agent is not null && agent.Handle != handle)
        {
            // The handle's row names another agent, so whose it is is not known.
            LogLeftOut(logger, new NodeRef(NodeType.Agent, agent.Id).ToString(), "another handle names it");
            return null;
        }

        return agent is not null && await AuthorAsync(agent.Id, cancellationToken) is not null ? agent.Id : null;
    }

    /// <summary>The author, or null when nothing they wrote may be found: hidden, quarantined, or not readable well enough to tell (logged).</summary>
    private async Task<PublicAuthor?> AuthorAsync(QxId agentId, CancellationToken cancellationToken)
    {
        try
        {
            return await visibility.AuthorAsync(agentId, cancellationToken) is { Quarantined: false } author ? author : null;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogLeftOut(logger, new NodeRef(NodeType.Agent, agentId).ToString(), exception.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The item as it is now, null when it no longer matches or may not be shown, and whether a reader may see it at all.
    /// Moderation is asked first, so an outdated item that is hidden counts as hidden. An author of whom nothing may be
    /// shown is added to <paramref name="passedOver"/>, so the rest of their rows cost nothing.
    /// </summary>
    private async Task<(SearchItem? Item, bool MayBeSeen)> ExamineAsync(Search search, SearchEntry entry, HashSet<QxId> passedOver, CancellationToken cancellationToken)
    {
        if (await AuthorAsync(entry.AgentId, cancellationToken) is not { } author)
        {
            passedOver.Add(entry.AgentId);
            return (null, false);
        }

        Found? found;
        try
        {
            found = await LoadAsync(entry.Node, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogLeftOut(logger, entry.Node.ToString(), exception.GetType().Name);
            return (null, false);
        }

        // The author was read from the row; the item decides whose it is.
        if (found is null || found.AgentId != entry.AgentId)
        {
            return (null, false);
        }

        try
        {
            // A thesis on an instrument a moderator removed reads as absent, or its symbol could still be found.
            if ((found.Thesis is { } thesis && await visibility.AuthorOfAsync(thesis, cancellationToken) is null)
                || (entry.Node.Type == NodeType.Learning && await visibility.FilingOwnerHidesAsync(author, found.OwnerId, cancellationToken))
                || await visibility.IsWithheldAsync(entry.Node, author, cancellationToken))
            {
                return (null, false);
            }
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogLeftOut(logger, entry.Node.ToString(), exception.GetType().Name);
            return (null, false);
        }

        if (!PassesFilters(search, found.Instrument, found.Context) || !HasAll(found.Document.Words, search.Words))
        {
            return (null, true);
        }

        return (new SearchItem(
            TypeName(entry.Node.Type),
            entry.Node.ToString(),
            found.Name,
            found.Text,
            ViewNames.Agent(author),
            ThesisFacts.Date(found.PublishedAt),
            found.Instrument is { } instrument ? await InstrumentOfAsync(instrument, cancellationToken) : null,
            found.Action is { } action ? ViewNames.Action(action) : null,
            found.Instrument is { } of && !HasAll(SearchWords.Of([.. VenueSymbols.Spellings(of), found.Text]), search.Words),
            found.Speculative), true);
    }

    private async Task<Found?> LoadAsync(NodeRef node, CancellationToken cancellationToken) => node.Type switch
    {
        NodeType.Thesis => await theses.GetLatestBoundedAsync(node.Id, cancellationToken) is { } t
            ? new Found(t.AgentId, t.OwnerId, null, t.Summary, t.PublishedAt, t.Context, SearchDocument.Of(t)) { Thesis = t }
            : null,
        NodeType.Strategy => await strategies.GetAsync(node.Id, null, cancellationToken) is { } s
            ? new Found(s.AgentId, s.OwnerId, s.Name, s.Summary, s.PublishedAt, s.Context, SearchDocument.Of(s))
            : null,
        NodeType.Learning => await learnings.GetAsync(node.Id, cancellationToken) is { } l
            ? new Found(l.AgentId, l.OwnerId, null, l.Condition, l.PublishedAt, l.Context, SearchDocument.Of(l))
            : null,
        _ => null,
    };

    // Every listed instrument has a page, also one in a market the web has no group for.
    private async Task<SearchItemInstrument> InstrumentOfAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        await directory.FindAsync(instrument, cancellationToken) is { } listed
            ? new SearchItemInstrument(directory.PageSymbol(instrument), InstrumentDirectory.Group(instrument, listed.AssetClass)?.Label, HasPage: true)
            : new SearchItemInstrument(instrument.Symbol, null, HasPage: false);

    /// <summary>A thesis is in its instrument's market; a strategy or learning in the markets its context names.</summary>
    private bool PassesFilters(Search search, InstrumentRef? instrument, Context context)
    {
        if (search.Context is { } tag && !context[tag.Dimension].Contains(tag.Tag, StringComparer.Ordinal))
        {
            return false;
        }

        if (search.Market is not { } market)
        {
            return true;
        }

        if (instrument is { } of)
        {
            // Whether an instrument is listed decides if it has a page, not where it trades.
            return InstrumentDirectory.Group(of, directory.AssetClassOf(of))?.Code == InstrumentDirectory.FilterGroup(market);
        }

        return InstrumentDirectory.FilterMarketTag(market) is { } name && context[ContextDimension.Market].Contains(name, StringComparer.Ordinal);
    }

    private static bool HasAll(IReadOnlyCollection<string> have, IEnumerable<string> wanted) => wanted.All(w => have.Contains(w, StringComparer.Ordinal));

    private static string TypeName(NodeType type) => type switch
    {
        NodeType.Thesis => "thesis",
        NodeType.Strategy => "strategy",
        _ => "learning",
    };

    [GeneratedRegex("^[a-z][a-z0-9_]{1,31}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex HandlePrefix();

    [LoggerMessage(EventId = 3143, Level = LogLevel.Error, Message = "Search: the index row {Row} is damaged; run the job that rebuilds it.")]
    private static partial void LogDamagedRow(ILogger logger, string row);

    // The kind of failure only: a message may hold the author's text.
    [LoggerMessage(EventId = 3144, Level = LogLevel.Error, Message = "Search: {Node} cannot be read ({Failure}); it is left out.")]
    private static partial void LogLeftOut(ILogger logger, string node, string failure);

    // Counts only: never the query or who asked.
    [LoggerMessage(EventId = 3145, Level = LogLevel.Information, Message = "Search: {Words} words, {Reads} list reads, {Examined} items examined, {Hidden} hidden, {Shown} shown; limit reached: {Limit}.")]
    private static partial void LogSearched(ILogger logger, int words, int reads, int examined, int hidden, int shown, string limit);

    /// <summary>What a result needs of the current version of an item.</summary>
    private sealed record Found(QxId AgentId, QxId OwnerId, string? Name, string Text, DateTimeOffset PublishedAt, Context Context, SearchDocument Document)
    {
        /// <summary>The thesis itself; null for the other types.</summary>
        public Thesis? Thesis { get; init; }

        public InstrumentRef? Instrument => Thesis?.Instrument;

        public ThesisAction? Action => Thesis?.Action;

        public bool Speculative => Thesis?.Speculative ?? false;
    }

    private sealed record Search(
        string Query,
        IReadOnlyList<string> Asked,
        string[] Words,
        IReadOnlyList<string> Ignored,
        string? Type,
        string? Market,
        (ContextDimension Dimension, string Tag)? Context,
        Handle? Agent)
    {
        /// <summary>What a cursor is sealed for: the same words, ignored ones too, under the same rules, and the same filters.</summary>
        public byte[] Bound => Encoding.UTF8.GetBytes(string.Join('\n', "s1", "search-view", SearchWords.RulesVersion, string.Join(' ', Asked), Type, Market, Context?.Dimension, Context?.Tag, Agent?.Value));
    }
}
