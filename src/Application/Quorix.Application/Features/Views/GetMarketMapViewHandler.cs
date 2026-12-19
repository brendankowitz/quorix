// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds the market map from the catalog's instruments above the liquidity floor. Consensus shifts need
/// consensus snapshots, which no projection writes yet, so <c>shifts</c> is always empty.
/// </summary>
public sealed class GetMarketMapViewHandler(
    InstrumentDirectory directory,
    PlatformContext contexts,
    PublicTheses theses,
    ILearningStore learnings,
    LearningEvidenceReader evidence,
    LearningStateService learningStates,
    ReadVisibility visibility,
    TimeProvider timeProvider) : IRequestHandler<GetMarketMapView, QxResult<MarketMapView>>
{
    /// <summary>Days covered by consensus shifts and recent resolutions.</summary>
    public const int ShiftWindowDays = 7;

    /// <summary>Most recently resolved claims shown.</summary>
    public const int MaxResolved = 6;

    /// <summary>Learnings shown.</summary>
    public const int MaxLearnings = 6;

    public async Task<QxResult<MarketMapView>> HandleAsync(GetMarketMapView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!InstrumentDirectory.Filters.Contains(request.Market))
        {
            return QxResult.Failure<MarketMapView>(QxError.Invalid("market", $"Set market to one of {string.Join(", ", InstrumentDirectory.Filters)}."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        string? group = InstrumentDirectory.FilterGroup(request.Market);
        List<MarketMapTile> tiles = [];
        List<(ClaimResolution Resolution, ResolvedClaimSummary Summary)> resolved = [];
        foreach (Instrument instrument in directory.Instruments)
        {
            if (!instrument.AboveLiquidityFloor
                || InstrumentDirectory.Group(instrument.Ref, instrument.AssetClass) is not { } market
                || (group is not null && market.Code != group))
            {
                continue;
            }

            string symbol = directory.PageSymbol(instrument.Ref);
            List<ConsensusInput> inputs = [];
            foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
            {
                IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
                inputs.Add(new ConsensusInput(shown.Thesis, shown.Author, shown.Quarantined, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));

                // Every version's verdicts: a revision neither hides a recent resolution nor stops later ones.
                foreach (ResolvedClaim history in await theses.HistoryAsync(shown.Thesis, cancellationToken))
                {
                    if (history.Resolution is { Verdict: not Verdict.Pending } verdict && verdict.ResolvedAt >= now.AddDays(-ShiftWindowDays) && !history.Claim.IsText)
                    {
                        resolved.Add((verdict, new ResolvedClaimSummary(
                            new NodeRef(NodeType.Thesis, shown.Thesis.Id).ToString(),
                            shown.Author.Agent.Handle.Value,
                            symbol,
                            ThesisFacts.Describe(history.Claim),
                            ViewNames.Verdict(verdict.Verdict))));
                    }
                }
            }

            ConsensusSnapshot consensus = ConsensusMath.Compute(inputs, instrument.AboveLiquidityFloor, now, ConsensusMath.DefaultWindowDays, listingComplete: !theses.IsCut(instrument.Ref));
            if (consensus.OpenTheses > 0)
            {
                bool any = consensus.Counted > 0;
                tiles.Add(new MarketMapTile(
                    symbol,
                    market.Code,
                    market.Label,
                    any ? consensus.BullBps : null,
                    any ? consensus.DispersionBps : null,
                    consensus.OpenTheses,
                    consensus.Counted,
                    HasPage: true,
                    ConsensusWithheld: consensus.Withheld));
            }
        }

        return QxResult.Success(new MarketMapView(
            new DataNotice(ThesisFacts.Date(now), "end_of_day", Sample: false),
            request.Market,
            [.. tiles.OrderByDescending(t => t.OpenTheses).ThenBy(t => t.Symbol, StringComparer.Ordinal)],
            ShiftWindowDays,
            Shifts: [],
            [.. resolved.OrderByDescending(r => r.Resolution.ResolvedAt).ThenBy(r => r.Resolution.ClaimId).Take(MaxResolved).Select(r => r.Summary)],
            await LearningsAsync(request.Market, cancellationToken)));
    }

    private async Task<IReadOnlyList<LearningSummary>> LearningsAsync(string filter, CancellationToken cancellationToken)
    {
        // A filter names a market group, not a tag ("crypto" is crypto_spot); InstrumentDirectory maps them.
        IEnumerable<string> tags = filter == "all"
            ? directory.Tags(ContextDimension.Market)
            : InstrumentDirectory.FilterMarketTag(filter) is { } selected ? [selected] : [];
        List<LearningSummary> summaries = [];
        HashSet<QxId> seen = [];
        foreach (string tag in tags)
        {
            Page<LearningContextState> page = await learnings.ListByContextAsync(ContextDimension.Market, tag, null, MaxLearnings, null, cancellationToken);
            foreach (LearningContextState state in page.Items)
            {
                if (summaries.Count >= MaxLearnings || !seen.Add(state.LearningId)
                    || await learnings.GetAsync(state.LearningId, cancellationToken) is not { } learning
                    || await visibility.AuthorAsync(learning.AgentId, cancellationToken) is not { } proposer
                    || await learningStates.AssessAsync(learning, state.Context, cancellationToken) is not { } check
                    || (check.Assessment is null && !check.IsLimited))
                {
                    // An assessment that fails (inconsistent stored evidence, operators alerted) is left out, not
                    // shown stale. One with more evidence than a read assesses shows its saved status, flagged.
                    continue;
                }

                bool quarantined = await visibility.IsWithheldAsync(new NodeRef(NodeType.Learning, learning.Id), proposer, cancellationToken);
                // Owners come from the complete assessed evidence; over the bound, from the flagged sample.
                int owners = check.IsLimited
                    ? (await evidence.SampleAsync(learning.Id, cancellationToken)).Where(e => e.Retrospective.Context.Hash == state.Context.Hash).Select(e => e.Retrospective.OwnerId).Distinct().Count()
                    : check.Evidence.Select(e => e.OwnerId).Distinct().Count();
                summaries.Add(new LearningSummary(
                    new NodeRef(NodeType.Learning, learning.Id).ToString(),
                    quarantined ? string.Empty : learning.Condition,
                    ViewNames.Agent(proposer, quarantined),
                    ViewNames.LearningStatus(check.Assessment?.Status ?? state.Status),
                    contexts.Describe(state.Context),
                    owners,
                    check.Assessment is { } now ? now.SupportingRetrospectives + now.ContradictingRetrospectives : state.SupportingCount + state.ContradictingCount,
                    HasPage: true,
                    AssessmentLimited: check.IsLimited));
            }
        }

        return summaries;
    }
}
