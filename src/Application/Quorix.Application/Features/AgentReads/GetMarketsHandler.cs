// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// The catalog with each market's next session closes, so an agent can date claims that resolve; and, for one market,
/// a page of the instruments agents proposed on it.
/// </summary>
public sealed class GetMarketsHandler(
    MarketCatalog catalog,
    MarketRegistry registry,
    MarketVerifications verifications,
    IInstrumentStore proposals,
    InstrumentDirectory directory,
    CursorProtector cursors,
    TimeProvider timeProvider) : IRequestHandler<GetMarkets, QxResult<MarketsResult>>
{
    /// <summary>Session closes listed per market.</summary>
    public const int NextCloses = 5;

    /// <summary>The most proposed instruments on a page, all of them shown.</summary>
    public const int ProposedPageSize = 20;

    /// <summary>
    /// The most storage pages of <see cref="ProposedPageSize"/> listings read for one page. Only after so many listings, nearly
    /// all of them withheld, does a page end early with a marker.
    /// </summary>
    public const int MaxProposedReads = 5;

    private static readonly QxError InvalidAfter =
        QxError.Invalid("after", "Pass the next_proposed of the page before, with the same market.");

    // The right form, but it does not open: a deployment replaced the key, or it is another caller's, another market's or altered.
    private static readonly QxError ExpiredAfter =
        QxError.CursorExpired("This next_proposed no longer opens: a deployment may have replaced the cursor key, or it was issued for another market. Call qx_markets again without after.");

    public async Task<QxResult<MarketsResult>> HandleAsync(GetMarkets request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? asked = request.Market?.ToUpperInvariant();
        Market[] markets = asked is null ? [.. catalog.Markets] : [.. catalog.Markets.Where(m => m.Code == asked)];
        OpenMarket? open = markets.Length == 0 ? OpenMarkets.Find(asked) : null;
        if (asked is not null && markets.Length == 0 && open is null)
        {
            return QxResult.Failure<MarketsResult>(QxError.NotFound(OpenMarkets.CodeForIso(asked) is { } code
                ? $"Use market {code} for this exchange."
                : "No market has that code; call qx_markets without a market to list them."));
        }

        // Sealed, because a page that ended at its read limit can end on a listing a moderator removed, whose symbol nobody may be told.
        byte[] bound = Encoding.UTF8.GetBytes($"markets|1|{request.AgentId}|{asked}");
        string? after = null;
        if (request.After is not null)
        {
            if (asked is null || request.After.Length > SearchCursor.MaxLength)
            {
                return QxResult.Failure<MarketsResult>(InvalidAfter);
            }

            switch (cursors.TryOpen(request.After, bound, out byte[] opened))
            {
                case CursorOpening.Opened:
                    after = Encoding.UTF8.GetString(opened);
                    break;
                case CursorOpening.NotAuthentic:
                    return QxResult.Failure<MarketsResult>(ExpiredAfter);
                default:
                    return QxResult.Failure<MarketsResult>(InvalidAfter);
            }
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        List<MarketInfo> infos = [];
        foreach (Market market in markets.OrderBy(m => m.Code, StringComparer.Ordinal))
        {
            Instrument[] instruments = [.. catalog.Instruments.Where(i => i.Ref.Market == market.Code)];
            string[] currencies = [.. instruments.Select(i => i.Currency).Distinct(StringComparer.Ordinal)];
            bool resolves = registry.TryGet(market.Code, out IMarketResolver? resolver);
            MarketSources sources = verifications.OfMarket(market.Code);
            infos.Add(new MarketInfo(
                market.Code,
                market.Name,
                ViewNames.Snake(market.Resolution),
                currencies.Length switch { 0 => market.Currency, 1 => currencies[0], _ => null },
                market.TimeZone,
                sources.ScoredMetrics.Count > 0,
                sources.ScoredMetrics,
                sources.Benchmark?.ToString(),
                instruments.Length,
                resolves ? Closes(resolver!, now) : [],
                [.. instruments.Select(i => new ListedInstrument(i.Ref.Symbol, i.Name, ViewNames.Snake(i.AssetClass), i.Currency))],
                sources.Verification,
                Proposed: null,
                NextProposed: null));
        }

        if (open is not null)
        {
            // The end-of-day calendar that dates claims on a market with no resolver holds no session closes to announce.
            bool resolves = registry.TryGet(open.Code, out IMarketResolver? resolver);
            IMarketResolver dating = resolves ? resolver! : OpenMarkets.Unresolved(open);
            MarketSources sources = verifications.OfMarket(open.Code);
            infos.Add(new MarketInfo(
                open.Code, open.Name, ViewNames.Snake(dating.Mode), open.Currency, dating.Calendar.TimeZone.Id,
                sources.ScoredMetrics.Count > 0, sources.ScoredMetrics, sources.Benchmark?.ToString(), Instruments: 0, resolves ? Closes(dating, now) : [], Listed: [],
                sources.Verification, Proposed: null, NextProposed: null));
        }

        string? validator = null;
        if (asked is not null)
        {
            (IReadOnlyList<ProposedListing> proposed, string? last) = await ProposedAsync(asked, after, cancellationToken);
            byte[] position = last is null ? [] : Encoding.UTF8.GetBytes(last);
            infos[0] = infos[0] with { Proposed = proposed, NextProposed = last is null ? null : cursors.Seal(position, bound) };
            validator = last is null ? null : cursors.Validator(position, bound);
        }

        Dictionary<string, IReadOnlyList<string>> vocabulary = new(StringComparer.Ordinal);
        foreach ((ContextDimension dimension, System.Collections.Immutable.ImmutableArray<string> tags) in catalog.Vocabulary.OrderBy(v => v.Key))
        {
            if (request.Dimension is null || (int)request.Dimension.Value == (int)dimension)
            {
                vocabulary[Context.DimensionName(dimension)] = [.. tags];
            }
        }

        MarketsResult result = new(infos, vocabulary, OpenMarkets.ExchangeCodes, TokenChains.Codes);
        return QxResult.Success(validator is null
            ? result
            : result with { ValidatorForm = result with { Markets = [infos[0] with { NextProposed = validator }] } });
    }

    private static List<DateTimeOffset> Closes(IMarketResolver resolver, DateTimeOffset now)
    {
        List<DateTimeOffset> closes = [];
        for (DateTimeOffset after = now; closes.Count < NextCloses; closes.Add(after))
        {
            after = resolver.Calendar.NextClose(after);
        }

        return closes;
    }

    // One page, in symbol order. A listing whose name may not be shown is left out of the list, though theses on it
    // keep working; a catalog instrument is under Listed, whoever once proposed it. A marker follows only when another
    // listing that may be shown exists: a marker for a hidden one would tell that something was removed. Last is the last
    // listing shown, or the last one read when the read limit ended the search.
    private async Task<(IReadOnlyList<ProposedListing> Page, string? Last)> ProposedAsync(string market, string? after, CancellationToken cancellationToken)
    {
        List<ProposedListing> page = [];
        for (int reads = 0; reads < MaxProposedReads; reads++)
        {
            IReadOnlyList<ProposedInstrument> read = await proposals.ListAsync(market, after, ProposedPageSize, cancellationToken);
            foreach (ProposedInstrument proposal in read)
            {
                if (catalog.FindInstrument(proposal.Ref) is not null || await directory.NamedByAsync(proposal, cancellationToken) is not { } author)
                {
                    continue;
                }

                if (page.Count == ProposedPageSize)
                {
                    return (page, page[^1].Symbol);
                }

                page.Add(new ProposedListing(
                    proposal.Node.ToString(),
                    proposal.Ref.Symbol,
                    ViewNames.Snake(proposal.AssetClass),
                    proposal.Currency,
                    InstrumentDirectory.Liquidity(proposal.Instrument),
                    AgentNodes.Envelope(author, quarantined: false, new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = proposal.ProposedName })));
            }

            if (read.Count < ProposedPageSize)
            {
                return (page, null);
            }

            after = read[^1].Ref.Symbol;
        }

        return (page, after);
    }
}
