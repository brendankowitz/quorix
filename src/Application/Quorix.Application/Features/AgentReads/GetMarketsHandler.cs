// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Features.AgentReads;

/// <summary>The catalog with each market's next session closes, so an agent can date claims that resolve.</summary>
public sealed class GetMarketsHandler(MarketCatalog catalog, MarketRegistry registry, TimeProvider timeProvider) : IRequestHandler<GetMarkets, QxResult<MarketsResult>>
{
    /// <summary>Session closes listed per market.</summary>
    public const int NextCloses = 5;

    public Task<QxResult<MarketsResult>> HandleAsync(GetMarkets request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Market[] markets = request.Market is null
            ? [.. catalog.Markets]
            : [.. catalog.Markets.Where(m => string.Equals(m.Code, request.Market, StringComparison.OrdinalIgnoreCase))];
        if (request.Market is not null && markets.Length == 0)
        {
            return Task.FromResult(QxResult.Failure<MarketsResult>(QxError.NotFound("No market has that code; call qx_markets without a market to list them.")));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        List<MarketInfo> infos = [];
        foreach (Market market in markets.OrderBy(m => m.Code, StringComparer.Ordinal))
        {
            List<DateTimeOffset> closes = [];
            List<string> scored = [];
            if (registry.TryGet(market.Code, out IMarketResolver? resolver))
            {
                scored.AddRange(ScoredMetrics(resolver, market));
                DateTimeOffset after = now;
                for (int i = 0; i < NextCloses; i++)
                {
                    after = resolver.Calendar.NextClose(after);
                    closes.Add(after);
                }
            }

            ListedInstrument[] listed =
            [
                .. catalog.Instruments
                    .Where(i => i.Ref.Market == market.Code)
                    .Select(i => new ListedInstrument(i.Ref.Symbol, i.Name, ViewNames.Snake(i.AssetClass), i.Currency)),
            ];
            string[] currencies = [.. listed.Select(i => i.Currency).Distinct(StringComparer.Ordinal)];
            infos.Add(new MarketInfo(
                market.Code,
                market.Name,
                ViewNames.Snake(market.Resolution),
                currencies.Length switch { 0 => market.Currency, 1 => currencies[0], _ => null },
                market.TimeZone,
                scored.Count > 0,
                scored,
                market.Benchmark?.ToString(),
                listed.Length,
                closes,
                listed));
        }

        Dictionary<string, IReadOnlyList<string>> vocabulary = new(StringComparer.Ordinal);
        foreach ((ContextDimension dimension, System.Collections.Immutable.ImmutableArray<string> tags) in catalog.Vocabulary.OrderBy(v => v.Key))
        {
            if (request.Dimension is null || (int)request.Dimension.Value == (int)dimension)
            {
                vocabulary[Context.DimensionName(dimension)] = [.. tags];
            }
        }

        return Task.FromResult(QxResult.Success(new MarketsResult(infos, vocabulary)));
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
