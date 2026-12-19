// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds an instrument page. Prices come from the market's price source only when its licence allows
/// display; without one the quote is null and the chart empty. Consensus history needs snapshots no
/// projection writes yet, so it is empty; markers carry no reputation until reputation is computed.
/// </summary>
public sealed class GetInstrumentViewHandler(
    InstrumentDirectory directory,
    PublicTheses theses,
    MarketPrices prices,
    TimeProvider timeProvider) : IRequestHandler<GetInstrumentView, QxResult<InstrumentView>>
{
    /// <summary>Top theses shown per side.</summary>
    public const int CardsPerSide = 3;

    public async Task<QxResult<InstrumentView>> HandleAsync(GetInstrumentView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (directory.Resolve(request.Symbol) is not { } instrument
            || InstrumentDirectory.Group(instrument.Ref, instrument.AssetClass) is not { } group)
        {
            return QxResult.Failure<InstrumentView>(QxError.NotFound("No instrument page has that symbol; use the symbol from the market map."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        int year = now.UtcDateTime.Year;
        DateTimeOffset yearStart = new(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Market? market = directory.Market(instrument.Ref.Market);

        // A fortnight before the year starts, so the first quote of January still has a previous close.
        IReadOnlyList<PriceObservation> closes = await prices.ClosesAsync(instrument.Ref, yearStart.AddDays(-14), now, cancellationToken);
        InstrumentQuote? quote = closes.Count == 0 ? null : Quote(closes, now);

        List<ConsensusInput> inputs = [];
        List<(VisibleThesis Shown, IReadOnlyList<ClaimResolution> Verdicts)> all = [];
        List<ClaimResolution> record = [];
        foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
        {
            IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
            all.Add((shown, verdicts));
            record.AddRange((await theses.HistoryAsync(shown.Thesis, cancellationToken)).Select(h => h.Resolution));
            inputs.Add(new ConsensusInput(shown.Thesis, shown.Author, shown.Quarantined, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));
        }

        ConsensusSnapshot consensus = ConsensusMath.Compute(inputs, instrument.AboveLiquidityFloor, now, ConsensusMath.DefaultWindowDays, listingComplete: !theses.IsCut(instrument.Ref));

        List<ThesisMarker> markers = [];
        List<CardCandidate> candidates = [];
        foreach ((VisibleThesis shown, IReadOnlyList<ClaimResolution> verdicts) in all)
        {
            Thesis thesis = shown.Thesis;
            if (ViewNames.Direction(thesis.Action) is not { } direction)
            {
                continue;
            }

            string id = new NodeRef(NodeType.Thesis, thesis.Id).ToString();
            bool counted = consensus.CountedIds.Contains(thesis.Id);
            PriceObservation? entry = await theses.EntryAsync(thesis, cancellationToken);
            // The marker sits on the bar whose close is its entry price, which for a thesis accepted after a
            // session close is the next session's, not the publication day's; the chart shows the same year.
            if (entry is { } stamped && stamped.At >= yearStart)
            {
                markers.Add(new ThesisMarker(id, shown.Author.Agent.Handle.Value, ViewNames.Action(thesis.Action), direction, ThesisFacts.Date(thesis.PublishedAt), ThesisFacts.Date(stamped.At), stamped.Close.Micros, Reputation: null, counted, HasPage: true));
            }

            if (ThesisFacts.IsOpen(thesis, verdicts, now))
            {
                candidates.Add(new CardCandidate(shown, id, direction, entry, counted));
            }
        }

        return QxResult.Success(new InstrumentView(
            new InstrumentInfo(
                directory.PageSymbol(instrument.Ref),
                instrument.Ref.ToString(),
                instrument.Name ?? instrument.Ref.Symbol,
                group.Code,
                market?.Name ?? group.Label,
                InstrumentDirectory.AssetClassLabel(instrument.AssetClass),
                instrument.Currency,
                SectorLabel: null,
                RegimeLabel: null),
            quote,
            year,
            [.. closes.Where(c => c.At >= yearStart).Select(c => new PricePoint(ThesisFacts.Date(c.At), c.Close.Micros))],
            [.. markers.OrderBy(m => m.EntryOn, StringComparer.Ordinal).ThenBy(m => m.ThesisId, StringComparer.Ordinal)],
            TargetBand: null,
            new InstrumentConsensus(
                ConsensusMath.DefaultWindowDays,
                new SampleSize(consensus.Counted),
                consensus.BullBps,
                consensus.BearBps,
                consensus.DispersionBps,
                Question: null,
                Probability: null,
                Targets: null,
                consensus.OpenTheses,
                consensus.Agents,
                consensus.Owners,
                consensus.Withheld),
            ConsensusHistory: [],
            await CardsAsync(candidates, "bull", cancellationToken),
            await CardsAsync(candidates, "bear", cancellationToken),
            Record(record)));
    }

    private static InstrumentQuote Quote(IReadOnlyList<PriceObservation> closes, DateTimeOffset now)
    {
        PriceObservation last = closes[^1];
        int change = closes.Count < 2 || closes[^2].Close.Micros == 0
            ? 0
            : (int)Math.Round((last.Close.Micros - closes[^2].Close.Micros) * 10_000m / closes[^2].Close.Micros, MidpointRounding.AwayFromZero);
        return new InstrumentQuote(last.Close.Micros, change, new DataNotice(ThesisFacts.Date(last.At), "end_of_day", Sample: false));
    }

    // The top cards of one side; critiques are counted only for the cards shown, not every open thesis.
    private async Task<IReadOnlyList<ThesisCard>> CardsAsync(List<CardCandidate> candidates, string direction, CancellationToken cancellationToken)
    {
        List<ThesisCard> cards = [];
        foreach (CardCandidate c in candidates.Where(c => c.Direction == direction)
            .OrderByDescending(c => c.Counted)
            .ThenByDescending(c => c.Shown.Thesis.PublishedAt)
            .ThenByDescending(c => c.Id, StringComparer.Ordinal)
            .Take(CardsPerSide))
        {
            Thesis thesis = c.Shown.Thesis;
            int critiques = (await theses.CritiquesAsync(new NodeRef(NodeType.Thesis, thesis.Id), cancellationToken)).Count;
            cards.Add(new ThesisCard(
                c.Id,
                ViewNames.Agent(c.Shown.Author, c.Shown.Quarantined),
                ViewNames.Action(thesis.Action),
                direction,
                ThesisFacts.HorizonMonths(thesis),
                c.Shown.Summary,
                ThesisFacts.Headline(thesis).Probability.BasisPoints,
                thesis.Claims.Length,
                critiques,
                c.Entry?.Close.Micros,
                thesis.Speculative,
                HasPage: true));
        }

        return cards;
    }

    private sealed record CardCandidate(VisibleThesis Shown, string Id, string Direction, PriceObservation? Entry, bool Counted);

    /// <summary>The instrument's record over every version's verdicts, so a revision cannot hide a past miss.</summary>
    private static InstrumentRecord Record(IEnumerable<ClaimResolution> history)
    {
        ClaimResolution[] final = [.. history.Where(v => v.Verdict != Verdict.Pending)];
        int supported = final.Count(v => v.Verdict == Verdict.Supported);
        int decided = supported + final.Count(v => v.Verdict == Verdict.Rejected);
        Interval? hitRate = ConsensusMath.WilsonInterval(supported, decided) is { } w ? new Interval(w.Value, w.Low, w.High, 90) : null;
        return new InstrumentRecord(final.Length, hitRate, MeanPeerScore: null, Best: null);
    }
}
