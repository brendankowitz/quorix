// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds the market map from every instrument with an open thesis: the catalog's, and the newest
/// <see cref="MaxProposed"/> that agents proposed and no moderator removed. Consensus shifts
/// compare each share with the one the stored versions and verdicts give for <see cref="ShiftWindowDays"/> ago
/// (<see cref="ConsensusReader.AsOfAsync"/>); an instrument with no counted thesis at either time has none.
/// </summary>
public sealed partial class GetMarketMapViewHandler(
    InstrumentDirectory directory,
    PlatformContext contexts,
    PublicTheses theses,
    ConsensusReader consensusReader,
    ILearningStore learnings,
    LearningStateService learningStates,
    ReadVisibility visibility,
    TimeProvider timeProvider,
    ILogger<GetMarketMapViewHandler> logger) : IRequestHandler<GetMarketMapView, QxResult<MarketMapView>>
{
    /// <summary>Days covered by consensus shifts and recent resolutions.</summary>
    public const int ShiftWindowDays = 7;

    /// <summary>Consensus shifts shown, largest first.</summary>
    public const int MaxShifts = 5;

    /// <summary>The smallest change in bull share listed as a shift: one point.</summary>
    public const int MinShiftBps = 100;

    /// <summary>Most recently resolved claims shown.</summary>
    public const int MaxResolved = 6;

    /// <summary>Learnings shown.</summary>
    public const int MaxLearnings = 6;

    /// <summary>The most instruments agents proposed that one map reads, newest first: each costs storage reads whether or not it has a thesis.</summary>
    public const int MaxProposed = 100;

    /// <summary>The most saved learning states one map read lists, across every market tag of the filter.</summary>
    public const int MaxLearningStatesScanned = 4 * MaxLearnings;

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
        List<ConsensusShift> shifts = [];
        List<(ClaimResolution Resolution, ResolvedClaimSummary Summary)> resolved = [];
        IReadOnlyList<Instrument> proposed = await ProposedAsync(group, cancellationToken);
        foreach (Instrument instrument in directory.Instruments.Where(i => InFilter(i, group)).Concat(proposed))
        {
            try
            {
                (MarketMapTile? tile, ConsensusShift? shift, IReadOnlyList<(ClaimResolution, ResolvedClaimSummary)> recent) = await InstrumentAsync(instrument, now, cancellationToken);
                resolved.AddRange(recent);
                if (tile is not null)
                {
                    tiles.Add(tile);
                }

                if (shift is not null)
                {
                    shifts.Add(shift);
                }
            }
            catch (EnforcementHistoryTooLongException exception)
            {
                // Whether a thesis on it may be shown cannot be told, so its consensus would be wrong: nothing of it is shown.
                LogHistoryOnInstrumentTooLong(logger, exception);
            }
        }

        return QxResult.Success(new MarketMapView(
            new DataNotice(ThesisFacts.Date(now), "end_of_day", Sample: false),
            request.Market,
            [.. tiles.OrderByDescending(t => t.OpenTheses).ThenBy(t => t.Symbol, StringComparer.Ordinal)],
            ShiftWindowDays,
            [.. shifts.OrderByDescending(s => Math.Abs(s.ChangeBps)).ThenBy(s => s.Symbol, StringComparer.Ordinal).Take(MaxShifts)],
            [.. resolved.OrderByDescending(r => r.Resolution.ResolvedAt).ThenBy(r => r.Resolution.ClaimId).Take(MaxResolved).Select(r => r.Summary)],
            await LearningsAsync(request.Market, cancellationToken)));
    }

    // The consensus a window ago; null when nothing counted then, or when a version of that time does not read.
    private async Task<ConsensusSnapshot?> BeforeAsync(InstrumentRef instrument, IReadOnlyList<VisibleThesis> listed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            return await consensusReader.AsOfAsync(instrument, listed, now.AddDays(-ShiftWindowDays), ConsensusMath.DefaultWindowDays, cancellationToken) is { Counted: > 0 } then
                ? then
                : null;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogShiftUnreadable(logger, instrument.ToString(), exception.GetType().Name);
            return null;
        }
    }

    // One instrument's tile, null when no thesis on it is open, its consensus shift, null when it is too small to list or not
    // known, and the claims on it resolved within the window.
    private async Task<(MarketMapTile? Tile, ConsensusShift? Shift, IReadOnlyList<(ClaimResolution Resolution, ResolvedClaimSummary Summary)> Resolved)> InstrumentAsync(
        Instrument instrument, DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<(ClaimResolution Resolution, ResolvedClaimSummary Summary)> resolved = [];
        (string Code, string Label) market = InstrumentDirectory.Group(instrument.Ref, instrument.AssetClass) ?? (InstrumentDirectory.OtherGroup, instrument.Ref.Market);
        string symbol = directory.PageSymbol(instrument.Ref);
        List<ConsensusInput> inputs = [];
        IReadOnlyList<VisibleThesis> listed = await theses.OnInstrumentAsync(instrument.Ref, cancellationToken);
        foreach (VisibleThesis shown in listed)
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

        ConsensusSnapshot consensus = await consensusReader.ComputeAsync(instrument.Ref, inputs, now, ConsensusMath.DefaultWindowDays, cancellationToken);
        if (consensus.OpenTheses == 0)
        {
            return (null, null, resolved);
        }

        bool any = consensus.Counted > 0;
        MarketMapTile tile = new(
            symbol,
            market.Code,
            market.Label,
            any ? consensus.BullBps : null,
            any ? consensus.DispersionBps : null,
            consensus.OpenTheses,
            consensus.Counted,
            HasPage: true,
            consensus.Withheld);
        ConsensusShift? shift = any
            && await BeforeAsync(instrument.Ref, listed, now, cancellationToken) is { } before
            && Math.Abs(consensus.BullBps - before.BullBps) >= MinShiftBps
                ? new ConsensusShift(symbol, market.Label, consensus.BullBps - before.BullBps, consensus.BullBps, consensus.DispersionBps, consensus.Counted, before.Counted)
                : null;
        return (tile, shift, resolved);
    }

    // The proposed instruments that may have a tile. The removal is read only for those with a thesis, one after the other.
    private async Task<IReadOnlyList<Instrument>> ProposedAsync(string? group, CancellationToken cancellationToken)
    {
        IReadOnlyList<Instrument> newest = await directory.NewestProposedAsync(i => InFilter(i, group), MaxProposed, cancellationToken);
        List<Instrument> shown = [];
        foreach (Instrument instrument in await theses.WithListedThesisAsync(newest, cancellationToken))
        {
            try
            {
                if (!await directory.IsRemovedAsync(instrument.Ref, cancellationToken))
                {
                    shown.Add(instrument);
                }
            }
            catch (EnforcementHistoryTooLongException exception)
            {
                // Whether it was removed cannot be told, so it is not shown. The symbol may be the reason for a removal: not logged.
                LogListingHistoryTooLong(logger, exception);
            }
        }

        return shown;
    }

    private static bool InFilter(Instrument instrument, string? group) =>
        group is null || InstrumentDirectory.Group(instrument.Ref, instrument.AssetClass)?.Code == group;

    private async Task<IReadOnlyList<LearningSummary>> LearningsAsync(string filter, CancellationToken cancellationToken)
    {
        // A filter names a market group, not a tag ("crypto" is crypto_spot); InstrumentDirectory maps them.
        IEnumerable<string> tags = filter == "all"
            ? directory.Tags(ContextDimension.Market)
            : InstrumentDirectory.FilterMarketTag(filter) is { } selected ? [selected] : [];
        List<LearningSummary> summaries = [];
        HashSet<QxId> seen = [];
        int scanned = 0;
        foreach (string tag in tags)
        {
            // Page by page until MaxLearnings are shown or MaxLearningStatesScanned states have been read, so
            // hidden or failing candidates at the head of a listing do not leave the list empty.
            string? token = null;
            do
            {
                if (summaries.Count >= MaxLearnings || scanned >= MaxLearningStatesScanned)
                {
                    return summaries;
                }

                Page<LearningContextState> page = await learnings.ListByContextAsync(ContextDimension.Market, tag, null, Math.Min(MaxLearnings, MaxLearningStatesScanned - scanned), token, cancellationToken);
                scanned += page.Items.Count;
                foreach (LearningContextState state in page.Items)
                {
                    if (summaries.Count >= MaxLearnings || !seen.Add(state.LearningId)
                        || await learnings.GetAsync(state.LearningId, cancellationToken) is not { } learning)
                    {
                        continue;
                    }

                    PublicAuthor proposer;
                    bool quarantined;
                    try
                    {
                        if (await visibility.AuthorAsync(learning.AgentId, cancellationToken) is not { } author
                            || await visibility.FilingOwnerHidesAsync(author, learning.OwnerId, cancellationToken))
                        {
                            continue;
                        }

                        proposer = author;
                        quarantined = await visibility.IsWithheldAsync(new NodeRef(NodeType.Learning, learning.Id), proposer, cancellationToken);
                    }
                    catch (EnforcementHistoryTooLongException exception)
                    {
                        LogHistoryTooLong(logger, new NodeRef(NodeType.Learning, learning.Id).ToString(), exception);
                        continue;
                    }

                    // Status and counts from the context's maintained tally, evaluated now.
                    LearningCheck check = await learningStates.AssessAsync(learning, state.Context, cancellationToken);
                    summaries.Add(new LearningSummary(
                        new NodeRef(NodeType.Learning, learning.Id).ToString(),
                        quarantined ? string.Empty : learning.Condition,
                        ViewNames.Agent(proposer, quarantined),
                        ViewNames.LearningStatus(check.Assessment.Status),
                        contexts.Describe(state.Context),
                        check.Tally.Owners,
                        check.Assessment.SupportingRetrospectives + check.Assessment.ContradictingRetrospectives,
                        HasPage: true,
                        AssessmentLimited: false));
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        return summaries;
    }

    // By type only: an exception's message can hold what an agent wrote.
    [LoggerMessage(EventId = 3103, Level = LogLevel.Error, Message = "Market map: an earlier version of a thesis on {Instrument} cannot be read ({Failure}); its consensus shift is left out.")]
    private static partial void LogShiftUnreadable(ILogger logger, string instrument, string failure);

    [LoggerMessage(EventId = 3105, Level = LogLevel.Error, Message = "Market map: a thesis on an instrument, or its author, has an enforcement history too long to read; the instrument is left out.")]
    private static partial void LogHistoryOnInstrumentTooLong(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3104, Level = LogLevel.Error, Message = "Market map: a listing has an enforcement history too long to read; it is left out.")]
    private static partial void LogListingHistoryTooLong(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3048, Level = LogLevel.Error, Message = "Market map: learning {Learning} has an enforcement history too long to read; it is left out.")]
    private static partial void LogHistoryTooLong(ILogger logger, string learning, Exception exception);
}
