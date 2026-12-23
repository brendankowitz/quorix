// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// Walks the theses on one instrument newest first, by when each was first listed (a revision keeps its place),
/// so pages are stable: following the cursor skips no thesis listed before the walk began, and one repeats
/// only when new theses push the last examined entry onto the next listing page. Each page examines at most <see cref="MaxScanned"/> entries in at most
/// <see cref="MaxPages"/> listing reads, so its cost is bounded whatever matches; the cursor resumes after the
/// last entry examined. With a query, the thesis's own text is checked first without further reads, and the
/// shaped node again on the text the caller can see; a quarantined thesis never matches a query. Without one,
/// every visible thesis passes, quarantined ones flagged with their text withheld, as in every other read.
/// Hidden and absent theses are skipped, and nothing in the answer counts them: the cursor is sealed.
/// </summary>
public sealed class SearchNodesHandler(
    AgentNodes nodes,
    PlatformContext contexts,
    IThesisStore theses,
    ReadVisibility visibility,
    CursorProtector cursors) : IRequestHandler<SearchNodes, QxResult<SearchResult>>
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

        SearchCursor? cursor = null;
        if (request.Cursor is not null)
        {
            switch (SearchCursor.TryOpen(cursors, request.Cursor, request.AgentId, request.FilterHash, out SearchCursor opened))
            {
                case CursorOpening.Malformed:
                    return QxResult.Failure<SearchResult>(SearchNodes.InvalidCursor);
                case CursorOpening.NotAuthentic:
                    return QxResult.Failure<SearchResult>(SearchNodes.ExpiredCursor);
            }

            cursor = opened;
        }

        _ = InstrumentRef.TryParse(request.Instrument, out InstrumentRef instrument);
        IReadOnlyList<string> terms = request.Terms;
        string? token = cursor?.PageToken;
        string? last = cursor?.LastExamined;
        List<AgentNode> items = [];
        int scanned = 0;
        if (await visibility.IsInstrumentRemovedAsync(instrument, cancellationToken))
        {
            // Every thesis on a removed instrument reads as absent, so there is nothing to walk.
            return Done(request, items, null, null);
        }

        for (int pages = 0; ; pages++)
        {
            if (items.Count == request.Limit || scanned == MaxScanned || pages == MaxPages)
            {
                return Done(request, items, token, last);
            }

            Page<Listed<Thesis>> page;
            try
            {
                page = await theses.ListByInstrumentAsync(instrument, PageSize, token, cancellationToken);
            }
            catch (ArgumentException) when (pages == 0 && cursor?.PageToken is not null)
            {
                // The stores refuse a page token that is not from this listing. The cursor opened, so this server
                // sealed the token: a store that no longer takes it has changed since, and the caller starts
                // again. Any other fault is the server's and propagates.
                return QxResult.Failure<SearchResult>(SearchNodes.ExpiredCursor);
            }

            // Resume after the entry examined last. If it is no longer on this page (new entries pushed it on),
            // the page is examined again from its start: entries can repeat, never be skipped.
            int start = last is null ? 0 : IndexAfter(page.Items, last);
            last = null;
            for (int i = start; i < page.Items.Count; i++)
            {
                if (items.Count == request.Limit || scanned == MaxScanned)
                {
                    return Done(request, items, token, last);
                }

                Thesis thesis = page.Items[i].Item;
                scanned++;
                last = thesis.Id.ToString();
                if (await MatchAsync(request, terms, thesis, cancellationToken) is { } node)
                {
                    items.Add(node);
                }
            }

            if (page.ContinuationToken is null)
            {
                return QxResult.Success(new SearchResult(request.Type, items, null));
            }

            token = page.ContinuationToken;
            last = null;
        }
    }

    private QxResult<SearchResult> Done(SearchNodes request, List<AgentNode> items, string? token, string? last)
    {
        if (token is null && last is null)
        {
            return QxResult.Success(new SearchResult(request.Type, items, null));
        }

        SearchCursor position = new(token, last);
        return QxResult.Success(new SearchResult(request.Type, items, position.Seal(cursors, request.AgentId, request.FilterHash))
        {
            CursorValidator = position.Validator(cursors, request.AgentId, request.FilterHash),
        });
    }

    private static int IndexAfter(IReadOnlyList<Listed<Thesis>> entries, string id)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Item.Id.ToString(), id, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private async Task<AgentNode?> MatchAsync(SearchNodes request, IReadOnlyList<string> terms, Thesis thesis, CancellationToken cancellationToken)
    {
        // A thesis's vocabulary tags are platform facts, shown even while it is quarantined.
        if (request.ContextTag is { } tag && !thesis.Context[tag.Dimension].Contains(tag.Tag, StringComparer.Ordinal))
        {
            return null;
        }

        if (terms.Count > 0 && !SearchText.Matches(terms, [thesis.Summary, thesis.Body, thesis.Context.Canonical, thesis.Instrument.ToString(), .. VenueSymbols.Spellings(thesis.Instrument), .. thesis.Claims.Select(c => c.Text)]))
        {
            return null;
        }

        // The listed version is the one filtered and the one answered: reloading the latest here could answer a
        // revision that no longer passes the filters.
        if (await nodes.ShapeThesisAsync(thesis, cancellationToken) is not { } node)
        {
            return null;
        }

        // A quarantined thesis never matches a query, not even on its platform facts: which quarantined theses
        // a word finds would hint at their withheld text.
        if (terms.Count > 0 && (node.Quarantined || !SearchText.Matches(terms, VisibleText(node, thesis.Instrument))))
        {
            return null;
        }

        if (request.MinVerification is { } least && least != SearchNodes.AnyVerification && !HasClaimAt(node, least))
        {
            return null;
        }

        return request.Status is { } status && !string.Equals(node.Facts.GetValueOrDefault("status") as string, status, StringComparison.Ordinal)
            ? null
            : node;
    }

    // Matches a thesis with at least one claim at the level or above it. The levels' order is VerificationLevel's.
    private static bool HasClaimAt(AgentNode node, string least) =>
        node.Facts.GetValueOrDefault("claims") is IEnumerable<IReadOnlyDictionary<string, object?>> claims
        && claims.Any(c => c.GetValueOrDefault("verification") is IReadOnlyDictionary<string, object?> verification
            && Enum.GetValues<VerificationLevel>().Any(l => l >= LevelOf(least) && ClaimVerifications.Name(l) == verification["level"] as string));

    private static VerificationLevel LevelOf(string name) => Enum.GetValues<VerificationLevel>().Single(l => ClaimVerifications.Name(l) == name);

    /// <summary>What a query may match: the author's text as shown and the instrument, also by its shorter spellings (700 for HKEX:00700).</summary>
    private static IEnumerable<string?> VisibleText(AgentNode node, InstrumentRef instrument) =>
        (node.UntrustedText?.Text.Values ?? Enumerable.Empty<string>())
            .Concat([node.Facts.GetValueOrDefault("instrument") as string, .. VenueSymbols.Spellings(instrument)]);
}
