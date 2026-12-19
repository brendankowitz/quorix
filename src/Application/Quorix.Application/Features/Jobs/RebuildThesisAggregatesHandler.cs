// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

public sealed partial class RebuildThesisAggregatesHandler(
    IThesisStore theses,
    IContentStore content,
    ITrackRecordStore trackRecords,
    ResolutionRecorder recorder,
    ListingReconciler listings,
    IJobCheckpointStore checkpoints,
    IAggregateReadinessStore readiness,
    TimeProvider timeProvider,
    ILogger<RebuildThesisAggregatesHandler> logger)
    : IRequestHandler<RebuildThesisAggregates, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "thesis-aggregates-rebuild";

    /// <summary>The most units (versions and retrospectives) one run works through.</summary>
    public const int MaxUnitsPerRun = 500;

    /// <summary>The families a completed pass makes ready.</summary>
    public static readonly IReadOnlyCollection<AggregateFamily> Families =
        [AggregateFamily.TrackRecords, AggregateFamily.Directions, AggregateFamily.RetrospectiveIndexes];

    private const int PageSize = 50;

    private const int RetrospectivePageSize = 50;

    // Agents recounted on an instrument in one step (one budget unit).
    private const int AgentsPerRecountStep = 10;

    // The sub-position of the recount step once the agent's own recount is done: then the last instrument agent done.
    private const string InstrumentRecount = "i:";

    // Steps within one thesis; the saved sub-position is the next version (Versions) or the retrospective page (Reviews).
    private const int Recount = 0;
    private const int Versions = 1;
    private const int Reviews = 2;
    private const int Reconcile = 3;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildThesisAggregates request, CancellationToken cancellationToken)
    {
        if (await readiness.BeginPassAsync(Job, timeProvider.GetUtcNow(), cancellationToken) is not { } pass)
        {
            return QxResult.Failure<JobRun>(JobFailures.ResetInProgress);
        }

        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        Position at = Position.Resume(pass, saved?.Value);
        Budget budget = new(MaxUnitsPerRun);
        int processed = 0;
        try
        {
            while (true)
            {
                // Every page read spends a unit, an empty one too (a store may return one with a token), so a run's
                // storage calls are bounded and its position is saved however sparse the list is.
                Page<QxId> page = await theses.ListThesisIdsAsync(PageSize, at.Page, cancellationToken);
                budget.TrySpend();
                foreach (QxId thesisId in page.Items.OrderBy(i => i.ToString(), StringComparer.Ordinal))
                {
                    string id = thesisId.ToString();
                    if (at.Thesis is { } current && string.CompareOrdinal(id, current) < 0)
                    {
                        continue;
                    }

                    if (at.Thesis != id)
                    {
                        at = at with { Thesis = id, Step = Recount, Sub = null };
                    }

                    try
                    {
                        at = await RebuildAsync(thesisId, at, pass, budget, cancellationToken);
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogThesisFailed(logger, thesisId, exception);
                        await readiness.RecordPassFailureAsync(Job, pass, cancellationToken);
                        at = at with { Step = Reconcile + 1, Sub = null };
                    }

                    if (at.Step <= Reconcile)
                    {
                        // Out of budget inside this thesis: the next run resumes at the saved step.
                        await checkpoints.SaveAsync(Job, at.Encode(), saved?.Version, cancellationToken);
                        return QxResult.Success(new JobRun(processed, Finished: false));
                    }

                    processed++;
                }

                if (page.ContinuationToken is null)
                {
                    break;
                }

                at = at with { Page = page.ContinuationToken, Thesis = null, Step = Recount, Sub = null };
                if (budget.Spent)
                {
                    await checkpoints.SaveAsync(Job, at.Encode(), saved?.Version, cancellationToken);
                    return QxResult.Success(new JobRun(processed, Finished: false));
                }
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the thesis it stopped in is resumed at its last saved step.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, at.Encode(), saved?.Version, cancellationToken);
            throw;
        }

        // The pass is complete: clear the position, then mark the families ready (a pass dropped meanwhile marks nothing).
        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, null, saved?.Version, cancellationToken);
        if (result.Status == ConditionalWriteStatus.Updated && !await readiness.FinishPassAsync(Job, pass, Families, cancellationToken))
        {
            // An item failed in this pass (logged as it did), or a reset began: the families stay closed, and the next
            // run starts a new pass that tries every item again.
            LogPassNotProved(logger, pass.Id);
        }

        return QxResult.Success(new JobRun(processed, result.Status == ConditionalWriteStatus.Updated));
    }

    // Works through the thesis from the saved step until it is done (Step past Reconcile) or the budget runs out.
    private async Task<Position> RebuildAsync(QxId thesisId, Position at, RebuildPass pass, Budget budget, CancellationToken cancellationToken)
    {
        if (await theses.GetAsync(thesisId, null, cancellationToken) is not { } latest)
        {
            return at with { Step = Reconcile + 1, Sub = null };
        }

        if (at.Step == Recount)
        {
            // Once per pass for each agent and instrument (the store skips a tally already recounted in this pass), so
            // damaged totals are repaired before this pass applies anything to them. The instrument is recounted a few
            // agents a step, a unit each, its position saved as the sub-position ("i:" and the last agent done), so a
            // large instrument is recounted across runs rather than past one run's time.
            if (at.Sub is null)
            {
                budget.TrySpend();
                await RecountAsync(() => trackRecords.RecountAgentAsync(latest.AgentId, pass.Id, cancellationToken), latest.AgentId.ToString(), pass, cancellationToken);
                at = at with { Sub = InstrumentRecount };
            }

            string? after = at.Sub.Length > InstrumentRecount.Length ? at.Sub[InstrumentRecount.Length..] : null;
            do
            {
                if (!budget.TrySpend())
                {
                    return at with { Sub = InstrumentRecount + after };
                }

                RecountStep? step = null;
                await RecountAsync(
                    async () => (step = await trackRecords.RecountInstrumentAsync(latest.Instrument, pass.Id, after, AgentsPerRecountStep, cancellationToken)).Result,
                    latest.Instrument.ToString(),
                    pass,
                    cancellationToken);
                after = step?.Next;
            }
            while (after is not null);
            at = at with { Step = Versions, Sub = "1" };
        }

        if (at.Step == Versions)
        {
            int version = int.Parse(at.Sub ?? "1", NumberStyles.None, CultureInfo.InvariantCulture);
            for (; version <= latest.Version; version++)
            {
                if (!budget.TrySpend())
                {
                    return at with { Sub = version.ToString(CultureInfo.InvariantCulture) };
                }

                VersionRef reference = new(thesisId, version);
                foreach (ClaimResolution verdict in await theses.GetResolutionsAsync(reference, cancellationToken))
                {
                    await recorder.ApplyCountsAsync(verdict, cancellationToken);
                }

                await theses.RepairRetrospectiveIndexAsync(reference, cancellationToken);
                await theses.RepairRetrospectiveLogAsync(reference, cancellationToken);
            }

            at = at with { Step = Reviews, Sub = null };
        }

        if (at.Step == Reviews)
        {
            // The review index of retrospectives published before it existed, dated at each one's publication.
            string? token = at.Sub;
            do
            {
                // A unit per page read, an empty one too, then one per retrospective.
                if (!budget.TrySpend())
                {
                    return at with { Sub = token };
                }

                Page<Retrospective> page = await content.ListRetrospectivesAsync(thesisId, RetrospectivePageSize, token, cancellationToken);
                foreach (Retrospective retrospective in page.Items)
                {
                    budget.TrySpend();
                    await content.RepairReviewAsync(retrospective, cancellationToken);
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
            at = at with { Step = Reconcile, Sub = null };
        }

        if (!await listings.ReconcileAsync(latest, cancellationToken))
        {
            // The author's standing kept changing, or a store kept refusing its decision as stale, so the projections may
            // not follow it yet (a walk was marked to settle them): the pass cannot vouch for this thesis, so it proves nothing and the next one tries again.
            LogReconcileUnsettled(logger, thesisId, pass.Id);
            await readiness.RecordPassFailureAsync(Job, pass, cancellationToken);
        }

        return at with { Step = Reconcile + 1, Sub = null };
    }

    private async Task RecountAsync(Func<Task<AggregateWrite>> recount, string subject, RebuildPass pass, CancellationToken cancellationToken)
    {
        try
        {
            if (await recount() == AggregateWrite.Applied)
            {
                LogRecounted(logger, subject);
            }
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogRecountFailed(logger, subject, exception);
            await readiness.RecordPassFailureAsync(Job, pass, cancellationToken);
        }
    }

    [LoggerMessage(EventId = 3029, Level = LogLevel.Warning, Message = "Thesis aggregates rebuild: pass {Pass} completed but proved nothing (an item failed in it, or a reset began); its families stay closed and the next run starts a new pass.")]
    private static partial void LogPassNotProved(ILogger logger, string pass);

    [LoggerMessage(EventId = 3034, Level = LogLevel.Warning, Message = "Thesis aggregates rebuild: the standing of the author of thesis {ThesisId} kept changing while it was reconciled; a walk will settle it, and pass {Pass} proves nothing.")]
    private static partial void LogReconcileUnsettled(ILogger logger, QxId thesisId, string pass);

    [LoggerMessage(EventId = 3025, Level = LogLevel.Warning, Message = "Thesis aggregates rebuild: the track record of {Subject} disagreed with its contribution rows and was recounted.")]
    private static partial void LogRecounted(ILogger logger, string subject);

    [LoggerMessage(EventId = 3026, Level = LogLevel.Error, Message = "Thesis aggregates rebuild: recounting the track record of {Subject} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogRecountFailed(ILogger logger, string subject, Exception exception);

    [LoggerMessage(EventId = 3023, Level = LogLevel.Error, Message = "Thesis aggregates rebuild: thesis {ThesisId} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogThesisFailed(ILogger logger, QxId thesisId, Exception exception);

    // Where the pass is: the thesis-list page, the thesis within it, its step and the step's sub-position.
    private sealed record Position(string Pass, string? Page, string? Thesis, int Step, string? Sub)
    {
        public string Encode() => JobPosition.Encode(Pass, Page, Thesis, Step.ToString(CultureInfo.InvariantCulture), Sub);

        // A position saved in another pass (the aggregates were dropped, or the last pass finished) is not resumed.
        public static Position Resume(RebuildPass pass, string? saved) =>
            JobPosition.Decode(saved, 5) is { } p
                && p[0] == pass.Id
                && int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out int resumed)
                ? new Position(pass.Id, p[1], p[2], resumed, p[4])
                : new Position(pass.Id, null, null, Recount, null);
    }
}
