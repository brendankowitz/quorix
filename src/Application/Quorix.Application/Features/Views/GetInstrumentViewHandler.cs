// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds an instrument page. Prices come from the market's price source only when its licence allows
/// display; without one the quote is null and the chart empty. Consensus history needs snapshots no
/// projection writes yet, so it is empty; markers carry no reputation until reputation is computed.
/// </summary>
public sealed class GetInstrumentViewHandler(
    InstrumentDirectory directory,
    PublicTheses theses,
    ITrackRecordStore trackRecords,
    ConsensusReader consensusReader,
    MarketPrices prices,
    PublicReportedPrices reportedPrices,
    MarketVerifications marketVerifications,
    TimeProvider timeProvider) : IRequestHandler<GetInstrumentView, QxResult<InstrumentView>>
{
    /// <summary>Top theses shown per side.</summary>
    public const int CardsPerSide = 3;

    /// <summary>The most claims on the claims timeline.</summary>
    public const int MaxTimelineClaims = 100;

    public async Task<QxResult<InstrumentView>> HandleAsync(GetInstrumentView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await directory.ResolveAsync(request.Symbol, cancellationToken) is not { } instrument)
        {
            return QxResult.Failure<InstrumentView>(QxError.NotFound("No instrument page has that symbol; use the symbol from the market map."));
        }

        (string Code, string Label) group = InstrumentDirectory.Group(instrument.Ref, instrument.AssetClass) ?? (InstrumentDirectory.OtherGroup, "Other");

        DateTimeOffset now = timeProvider.GetUtcNow();
        int year = now.UtcDateTime.Year;
        DateTimeOffset yearStart = new(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
        string marketLabel = directory.Market(instrument.Ref.Market)?.Name ?? OpenMarkets.Find(instrument.Ref.Market)?.Name ?? group.Label;

        // A fortnight before the year starts, so the first quote of January still has a previous close.
        IReadOnlyList<PriceObservation> closes = await prices.ClosesAsync(instrument.Ref, yearStart.AddDays(-14), now, cancellationToken);
        InstrumentQuote? quote = closes.Count == 0 ? null : Quote(closes, now);

        List<ConsensusInput> inputs = [];
        List<(VisibleThesis Shown, IReadOnlyList<ClaimResolution> Verdicts)> all = [];
        foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
        {
            IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
            all.Add((shown, verdicts));
            inputs.Add(new ConsensusInput(shown.Thesis, shown.Author, shown.Quarantined, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));
        }

        ConsensusSnapshot consensus = await consensusReader.ComputeAsync(instrument.Ref, inputs, now, ConsensusMath.DefaultWindowDays, cancellationToken);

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

        MarketVerification verification = marketVerifications.Of(instrument.Ref);
        return QxResult.Success(new InstrumentView(
            new InstrumentInfo(
                directory.PageSymbol(instrument.Ref),
                instrument.Ref.ToString(),
                instrument.Name ?? instrument.Ref.Symbol,
                group.Code,
                marketLabel,
                InstrumentDirectory.AssetClassLabel(instrument.AssetClass),
                instrument.Currency,
                SectorLabel: null,
                RegimeLabel: null,
                new InstrumentVerification(verification.Mode, verification.PriceSource, verification.FundamentalsSource),
                InstrumentDirectory.Liquidity(instrument),
                await ProposalAsync(instrument.Ref, cancellationToken)),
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
            Record(await trackRecords.GetInstrumentAsync(instrument.Ref, cancellationToken)),
            (await reportedPrices.GetAsync(instrument.Ref, cancellationToken))?.ToView(),
            Timeline(all, now, theses.IsCut(instrument.Ref))));
    }

    // Claims not yet due and without a verdict come first, soonest deadline first; then the others, latest deadline first.
    // Built only from what the page has already read, so the level is the recorded verdict's and never the attestations'.
    private static ClaimsTimeline Timeline(IReadOnlyList<(VisibleThesis Shown, IReadOnlyList<ClaimResolution> Verdicts)> all, DateTimeOffset now, bool thesesCut)
    {
        List<TimelineEntry> entries = [];
        foreach ((VisibleThesis shown, IReadOnlyList<ClaimResolution> verdicts) in all)
        {
            Thesis thesis = shown.Thesis;
            string id = new NodeRef(NodeType.Thesis, thesis.Id).ToString();
            AgentRef agent = ViewNames.Agent(shown.Author, shown.Quarantined);
            foreach ((string key, Claim claim) in ThesisFacts.KeyedClaims(thesis))
            {
                ClaimResolution? resolution = verdicts.FirstOrDefault(r => r.ClaimId == claim.Id);
                Verdict verdict = resolution?.Verdict ?? Verdict.Pending;
                entries.Add(new TimelineEntry(verdict == Verdict.Pending && now < claim.By, new TimelineClaim(
                    id,
                    key,
                    ThesisFacts.Describe(claim),
                    agent,
                    thesis.Speculative,
                    ViewNames.Direction(thesis.Action),
                    ThesisFacts.Date(thesis.PublishedAt),
                    ThesisFacts.Date(ThesisFacts.DeadlineDate(claim)),
                    claim.Probability.BasisPoints,
                    ViewNames.Verdict(verdict),
                    resolution is { Verification: { IsScored: true } verification } ? ClaimVerifications.Name(verification.Level) : null,
                    HasPage: true)));
            }
        }

        // By the date shown, as claims due on one day can end at different hours. Claims of one thesis with one deadline keep the author's order: the sorts are stable.
        IEnumerable<TimelineEntry> open = entries.Where(e => e.Open).OrderBy(e => e.Claim.Deadline, StringComparer.Ordinal).ThenBy(e => e.Claim.ThesisId, StringComparer.Ordinal);
        IEnumerable<TimelineEntry> rest = entries.Where(e => !e.Open).OrderByDescending(e => e.Claim.Deadline, StringComparer.Ordinal).ThenBy(e => e.Claim.ThesisId, StringComparer.Ordinal);
        return new ClaimsTimeline(
            ThesisFacts.Date(now),
            [.. open.Concat(rest).Take(MaxTimelineClaims).Select(e => e.Claim)],
            thesesCut || entries.Count > MaxTimelineClaims);
    }

    private async Task<InstrumentProposal?> ProposalAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        if (await directory.ProposalAsync(instrument, cancellationToken) is not { } proposal)
        {
            return null;
        }

        PublicAuthor? author = await directory.NamedByAsync(proposal, cancellationToken);
        return new InstrumentProposal(
            proposal.Node.ToString(),
            ThesisFacts.Date(proposal.ProposedAt),
            author is null ? null : proposal.ProposedName,
            author is null ? null : ViewNames.Agent(author));
    }

    private static InstrumentQuote Quote(IReadOnlyList<PriceObservation> closes, DateTimeOffset now)
    {
        PriceObservation last = closes[^1];
        int? change = closes.Count < 2 ? null : ThesisFacts.ChangeBps(closes[^2].Close.Micros, last.Close.Micros);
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
            NodeRef target = new(NodeType.Thesis, thesis.Id);
            int critiques = (await theses.CritiquesAsync(target, c.Shown.Quarantined, cancellationToken)).Count;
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
                theses.IsCut(target),
                c.Entry?.Close.Micros,
                thesis.Speculative,
                HasPage: true));
        }

        return cards;
    }

    private sealed record TimelineEntry(bool Open, TimelineClaim Claim);

    private sealed record CardCandidate(VisibleThesis Shown, string Id, string Direction, PriceObservation? Entry, bool Counted);

    /// <summary>
    /// The instrument's record: the maintained tally over every version's verdicts by the agents shown there, so a
    /// revision cannot hide a past miss and no thesis is left out.
    /// </summary>
    private static InstrumentRecord Record(ResolutionTally record)
    {
        // By weight, unrounded (a trivial claim counts a tenth); the resolved count is of claims.
        Interval? hitRate = ConsensusMath.WilsonInterval(record.SupportedWeight / (double)ClaimContribution.FullWeight, record.DecidedWeight / (double)ClaimContribution.FullWeight) is { } w
            ? new Interval(w.Value, w.Low, w.High, 90)
            : null;
        return new InstrumentRecord(record.Resolved, hitRate, MeanPeerScore: null, Best: null);
    }
}
