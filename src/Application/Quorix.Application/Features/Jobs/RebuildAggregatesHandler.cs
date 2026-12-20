// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

public sealed partial class RebuildAggregatesHandler(
    IMaintenanceStore maintenance,
    IThesisStore theses,
    ILearningStore learnings,
    IEdgeStore edges,
    IContentStore content,
    ILearningEvidenceStore evidence,
    ResolutionRecorder recorder,
    ListingReconciler listings,
    LearningStateService states,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildAggregatesHandler> logger)
    : IRequestHandler<RebuildAggregates, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "aggregates-rebuild";

    /// <summary>The most theses and learnings one run works through before it saves its position and stops.</summary>
    public const int MaxItemsPerRun = 2_000;

    /// <summary>
    /// The most list pages one run reads, empty ones included (a store may answer with an empty page that carries a
    /// token), so a run's storage calls stay bounded however sparse the lists are.
    /// </summary>
    public const int MaxPagesPerRun = 500;

    /// <summary>The refusal when publishing is not paused.</summary>
    public static QxError NotPaused { get; } = QxError.Conflict(
        "The aggregates rebuild is not safe under live traffic: pause publishing first (job publishing-pause), then run it again.");

    private const int PageSize = 50;
    private const int ClearBatch = 1_000;
    private const int LinkPageSize = 100;

    // Pages, empty ones included, read for the first counted row of a context with no saved state.
    private const int MaxContextPages = 20;

    // The saved position: the phase, then the continuation token of its list (empty for its first page).
    private const string ThesesPhase = "theses";
    private const string LearningsPhase = "learnings";
    private const char Separator = '|';

    public async Task<QxResult<JobRun>> HandleAsync(RebuildAggregates request, CancellationToken cancellationToken)
    {
        if (!await maintenance.IsPublishingPausedAsync(cancellationToken))
        {
            return QxResult.Failure<JobRun>(NotPaused);
        }

        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        Run run = new() { Version = saved?.Version };
        (string phase, string? token) = Decode(saved?.Value);
        if (phase.Length == 0)
        {
            // A new rebuild: everything maintained goes, then the walk recomputes it from the source rows.
            int cleared = 0;
            for (int found; (found = await maintenance.ClearAggregatesAsync(ClearBatch, cancellationToken)) > 0;)
            {
                cleared += found;
            }

            LogCleared(logger, cleared);
            (phase, token) = (ThesesPhase, null);
            await SaveAsync(run, phase, token, cancellationToken);
        }

        if (phase == ThesesPhase)
        {
            if (!await WalkAsync(run, phase, token, (t, ct) => theses.ListThesisIdsAsync(PageSize, t, ct), RebuildThesisAsync, LogThesisFailed, cancellationToken))
            {
                return QxResult.Success(new JobRun(run.Processed, Finished: false));
            }

            (phase, token) = (LearningsPhase, null);
        }

        if (!await WalkAsync(run, phase, token, (t, ct) => learnings.ListLearningIdsAsync(PageSize, t, ct), RebuildLearningAsync, LogLearningFailed, cancellationToken))
        {
            return QxResult.Success(new JobRun(run.Processed, Finished: false));
        }

        // Done: the next run is a new rebuild. Publishing stays paused until the operator resumes it.
        await checkpoints.SaveAsync(Job, null, run.Version, cancellationToken);
        LogFinished(logger, run.Processed, run.Failed);
        return QxResult.Success(new JobRun(run.Processed, Finished: true));
    }

    // Walks one list from the token, saving the position after every page; false when the run's bound stopped it first.
    private async Task<bool> WalkAsync(
        Run run,
        string phase,
        string? token,
        Func<string?, CancellationToken, Task<Page<QxId>>> list,
        Func<QxId, CancellationToken, Task<bool>> rebuild,
        Action<ILogger, QxId, Exception> logFailed,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            Page<QxId> page = await list(token, cancellationToken);
            run.Pages++;
            foreach (QxId id in page.Items)
            {
                bool settled;
                try
                {
                    settled = await rebuild(id, cancellationToken);
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    logFailed(logger, id, exception);
                    settled = false;
                }

                run.Processed++;
                run.Failed += settled ? 0 : 1;
            }

            token = page.ContinuationToken;
            if (token is null)
            {
                // The next phase from its first page; after the last phase, the finishing save clears the position.
                if (phase == ThesesPhase)
                {
                    await SaveAsync(run, LearningsPhase, null, cancellationToken);
                }

                return true;
            }

            await SaveAsync(run, phase, token, cancellationToken);
            if (run.Processed >= MaxItemsPerRun || run.Pages >= MaxPagesPerRun)
            {
                return false;
            }
        }
    }

    // The thesis's verdicts, every version's, then its latest version's listing; false when the reconciliation did not settle.
    private async Task<bool> RebuildThesisAsync(QxId thesisId, CancellationToken cancellationToken)
    {
        if (await theses.GetAsync(thesisId, null, cancellationToken) is not { } latest)
        {
            return true;
        }

        for (int v = 1; v <= latest.Version; v++)
        {
            foreach (ClaimResolution verdict in await theses.GetResolutionsAsync(new VersionRef(thesisId, v), cancellationToken))
            {
                await recorder.ApplyCountsAsync(verdict, cancellationToken);
            }
        }

        if (!await listings.ReconcileAsync(latest, cancellationToken))
        {
            // The author's standing kept changing, or a store kept refusing its decision as stale: a walk was marked to
            // settle it.
            LogReconcileUnsettled(logger, thesisId);
            return false;
        }

        return true;
    }

    // The learning's linked retrospectives, then its contexts' states; false when a link conflicted.
    private async Task<bool> RebuildLearningAsync(QxId learningId, CancellationToken cancellationToken)
    {
        if (await learnings.GetAsync(learningId, cancellationToken) is not { } learning)
        {
            return true;
        }

        NodeRef from = new(NodeType.Learning, learningId);
        bool consistent = true;

        // A proposal's own retrospectives are recorded by its projection even where no link edge was written.
        foreach (QxId retrospectiveId in learning.DerivedFrom)
        {
            consistent &= await RecordAsync(learning, from, retrospectiveId, EdgeType.DerivedFrom, cancellationToken);
        }

        foreach (EdgeType stance in new[] { EdgeType.DerivedFrom, EdgeType.ContradictedBy })
        {
            string? token = null;
            do
            {
                Page<Edge> page = await edges.ListOutgoingAsync(from, stance, LinkPageSize, token, cancellationToken);
                foreach (Edge edge in page.Items.Where(e => e.To.Type == NodeType.Retrospective))
                {
                    consistent &= await RecordAsync(learning, from, edge.To.Id, stance, cancellationToken);
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        // The learning's own context first: it is always refreshed, whether or not it has evidence yet.
        Refreshed(await states.RefreshAsync(learning, learning.Context, cancellationToken));
        string? contexts = null;
        do
        {
            Page<string> page = await evidence.ListContextsAsync(learning.Id, LinkPageSize, contexts, cancellationToken);
            foreach (string hash in page.Items.Where(h => h != learning.Context.Hash))
            {
                if (await ContextOfAsync(learning.Id, hash, cancellationToken) is { } context)
                {
                    Refreshed(await states.RefreshAsync(learning, context, cancellationToken));
                }
            }

            contexts = page.ContinuationToken;
        }
        while (contexts is not null);
        return consistent;
    }

    // A state that could not be saved fails the learning.
    private static void Refreshed(QxResult<LearningContextState> state)
    {
        if (!state.IsSuccess)
        {
            throw new InvalidOperationException($"A learning state could not be refreshed: {state.Error!.Message}");
        }
    }

    // Records one linked retrospective's decision; false when the link conflicts with another of the learning's links
    // (not recorded, and the integrity alert raised).
    private async Task<bool> RecordAsync(Learning learning, NodeRef from, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken)
    {
        if (await content.GetRetrospectiveAsync(retrospectiveId, cancellationToken) is not { } retrospective)
        {
            return true;
        }

        NodeRef to = new(NodeType.Retrospective, retrospectiveId);
        EdgeType opposite = stance == EdgeType.DerivedFrom ? EdgeType.ContradictedBy : EdgeType.DerivedFrom;
        if ((stance == EdgeType.ContradictedBy && learning.DerivedFrom.Contains(retrospectiveId))
            || await edges.GetAsync(opposite, from, to, cancellationToken) is not null)
        {
            states.ReportInconsistent(learning, retrospective);
            return false;
        }

        // A decision already recorded with the other stance is reported (event 3001) by the service itself; one that did
        // not settle (the contributor's standing kept changing) fails the learning, and a walk was marked to settle it.
        QxResult<Context> recorded = await states.RecordDecisionAsync(learning, retrospective, stance, cancellationToken);
        return recorded.IsSuccess || recorded.Error!.Code != QxErrorCodes.Conflict
            ? recorded.IsSuccess
            : throw new InvalidOperationException(recorded.Error.Message);
    }

    // The context a tally is kept for: from the saved state, or else from a retrospective counted in it.
    private async Task<Context?> ContextOfAsync(QxId learningId, string hash, CancellationToken cancellationToken)
    {
        if (await learnings.GetStateAsync(learningId, hash, cancellationToken) is { } state)
        {
            return state.Value.Context;
        }

        foreach (EdgeType stance in new[] { EdgeType.DerivedFrom, EdgeType.ContradictedBy })
        {
            // The first counted row, read across pages: a page may come back empty with more behind it.
            (IReadOnlyList<CountedEvidence> counted, bool cut) = await PageReads.HeadAsync(
                (token, wanted) => evidence.ListCountedAsync(learningId, hash, stance, wanted, token, cancellationToken), 1, MaxContextPages);
            if (cut)
            {
                throw new InvalidOperationException($"No counted row of context {hash} of learning {learningId} was found in {MaxContextPages} pages.");
            }

            if (counted.Count > 0 && await content.GetRetrospectiveAsync(counted[0].RetrospectiveId, cancellationToken) is { } retrospective)
            {
                return retrospective.Context;
            }
        }

        return null;
    }

    // Conditional on the position this run read or last saved, so two runs at once cannot both go on.
    private async Task SaveAsync(Run run, string phase, string? token, CancellationToken cancellationToken)
    {
        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, phase + Separator + token, run.Version, cancellationToken);
        run.Version = result.Status == ConditionalWriteStatus.Updated
            ? result.Version
            : throw new InvalidOperationException("Another aggregates rebuild moved the saved position; run one at a time.");
    }

    // The saved phase and its list's token; an empty phase for a new rebuild (nothing saved, or the last one finished).
    private static (string Phase, string? Token) Decode(string? position)
    {
        if (position is null || position.IndexOf(Separator, StringComparison.Ordinal) is not (> 0 and int at))
        {
            return (string.Empty, null);
        }

        string phase = position[..at];
        string token = position[(at + 1)..];
        return phase is ThesesPhase or LearningsPhase ? (phase, token.Length == 0 ? null : token) : (string.Empty, null);
    }

    // What this run has done, and the version of the position it last saved.
    private sealed class Run
    {
        public VersionToken? Version { get; set; }

        public int Processed { get; set; }

        public int Pages { get; set; }

        public int Failed { get; set; }
    }

    [LoggerMessage(EventId = 3023, Level = LogLevel.Error, Message = "Aggregates rebuild: thesis {ThesisId} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogThesisFailed(ILogger logger, QxId thesisId, Exception exception);

    [LoggerMessage(EventId = 3024, Level = LogLevel.Error, Message = "Aggregates rebuild: learning {LearningId} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogLearningFailed(ILogger logger, QxId learningId, Exception exception);

    [LoggerMessage(EventId = 3034, Level = LogLevel.Warning, Message = "Aggregates rebuild: the standing of the author of thesis {ThesisId} kept changing while it was reconciled; a walk will settle it.")]
    private static partial void LogReconcileUnsettled(ILogger logger, QxId thesisId);

    [LoggerMessage(EventId = 3036, Level = LogLevel.Information, Message = "Aggregates rebuild: cleared {Cleared} aggregate rows; recomputing from the source rows.")]
    private static partial void LogCleared(ILogger logger, int cleared);

    [LoggerMessage(EventId = 3037, Level = LogLevel.Warning, Message = "Aggregates rebuild finished: {Processed} theses and learnings, {Failed} not settled (logged above). Publishing is still paused; resume it with job publishing-resume.")]
    private static partial void LogFinished(ILogger logger, int processed, int failed);
}
