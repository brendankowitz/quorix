// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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
    TimeProvider timeProvider) : IRequestHandler<GetMarkets, QxResult<MarketsResult>>
{
    /// <summary>Session closes listed per market.</summary>
    public const int NextCloses = 5;

    /// <summary>Proposed instruments read per page. Those whose name is withheld are left out, so a page can hold fewer.</summary>
    public const int ProposedPageSize = 20;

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

        string? after = null;
        if (request.After is not null)
        {
            if (!InstrumentRef.TryParse($"{asked}:{request.After}", out InstrumentRef last))
            {
                return QxResult.Failure<MarketsResult>(QxError.Invalid("after", "Pass the next_proposed of the page before, with the same market."));
            }

            after = last.Symbol;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        List<MarketInfo> infos = [];
        foreach (Market market in markets.OrderBy(m => m.Code, StringComparer.Ordinal))
        {
            Instrument[] instruments = [.. catalog.Instruments.Where(i => i.Ref.Market == market.Code)];
            string[] currencies = [.. instruments.Select(i => i.Currency).Distinct(StringComparer.Ordinal)];
            bool resolves = registry.TryGet(market.Code, out IMarketResolver? resolver);
            string[] scored = resolves ? [.. ScoredMetrics(resolver!, market)] : [];
            infos.Add(new MarketInfo(
                market.Code,
                market.Name,
                ViewNames.Snake(market.Resolution),
                currencies.Length switch { 0 => market.Currency, 1 => currencies[0], _ => null },
                market.TimeZone,
                scored.Length > 0,
                scored,
                market.Benchmark?.ToString(),
                instruments.Length,
                resolves ? Closes(resolver!, now) : [],
                [.. instruments.Select(i => new ListedInstrument(i.Ref.Symbol, i.Name, ViewNames.Snake(i.AssetClass), i.Currency))],
                instruments.Length > 0 ? verifications.Of(instruments[0].Ref) : MarketVerifications.NoSource,
                Proposed: null,
                NextProposed: null));
        }

        if (open is not null)
        {
            IMarketResolver dating = registry.TryGet(open.Code, out IMarketResolver? resolver) ? resolver : OpenMarkets.Unresolved(open);
            infos.Add(new MarketInfo(
                open.Code, open.Name, ViewNames.Snake(dating.Mode), open.Currency, dating.Calendar.TimeZone.Id,
                Scored: false, ScoredMetrics: [], Benchmark: null, Instruments: 0, Closes(dating, now), Listed: [],
                MarketVerifications.NoSource, Proposed: null, NextProposed: null));
        }

        if (asked is not null)
        {
            (IReadOnlyList<ProposedListing> proposed, string? next) = await ProposedAsync(asked, after, cancellationToken);
            infos[0] = infos[0] with { Proposed = proposed, NextProposed = next };
        }

        Dictionary<string, IReadOnlyList<string>> vocabulary = new(StringComparer.Ordinal);
        foreach ((ContextDimension dimension, System.Collections.Immutable.ImmutableArray<string> tags) in catalog.Vocabulary.OrderBy(v => v.Key))
        {
            if (request.Dimension is null || (int)request.Dimension.Value == (int)dimension)
            {
                vocabulary[Context.DimensionName(dimension)] = [.. tags];
            }
        }

        return QxResult.Success(new MarketsResult(infos, vocabulary, OpenMarkets.ExchangeCodes, TokenChains.Codes));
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
    // keep working; a catalog instrument is under Listed, whoever once proposed it.
    private async Task<(IReadOnlyList<ProposedListing> Page, string? Next)> ProposedAsync(string market, string? after, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProposedInstrument> read = await proposals.ListAsync(market, after, ProposedPageSize, cancellationToken);
        List<ProposedListing> page = [];
        foreach (ProposedInstrument proposal in read)
        {
            if (catalog.FindInstrument(proposal.Ref) is null && await directory.NamedByAsync(proposal, cancellationToken) is { } author)
            {
                page.Add(new ProposedListing(
                    proposal.Node.ToString(),
                    proposal.Ref.Symbol,
                    ViewNames.Snake(proposal.AssetClass),
                    proposal.Currency,
                    InstrumentDirectory.Liquidity(proposal.Instrument),
                    AgentNodes.Envelope(author, quarantined: false, new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = proposal.ProposedName })));
            }
        }

        return (page, read.Count == ProposedPageSize ? read[^1].Ref.Symbol : null);
    }

    // The metrics an enabled official source resolves on the market, in the order claims list them: the price metrics
    // when a price source is licensed (excess return only with a benchmark), then the supported fundamentals metrics.
    private static IEnumerable<string> ScoredMetrics(IMarketResolver resolver, Market market)
    {
        if (resolver.IsScored)
        {
            yield return ClaimMetrics.Price;
            yield return ClaimMetrics.Return;
            if (market.Benchmark is not null)
            {
                yield return ClaimMetrics.ExcessReturn;
            }
        }

        if (resolver.Fundamentals is { Enabled: true } fundamentals)
        {
            foreach (string metric in FundamentalsMetrics.All.Where(fundamentals.Supports))
            {
                yield return metric;
            }
        }
    }
}
