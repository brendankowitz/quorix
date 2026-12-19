// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

public sealed partial class RebuildLearningAggregatesHandler(
    ILearningStore learnings,
    IEdgeStore edges,
    IContentStore content,
    ILearningEvidenceStore evidence,
    LearningStateService states,
    IJobCheckpointStore checkpoints,
    IAggregateReadinessStore readiness,
    TimeProvider timeProvider,
    ILogger<RebuildLearningAggregatesHandler> logger)
    : IRequestHandler<RebuildLearningAggregates, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "learning-aggregates-rebuild";

    /// <summary>The most units (linked retrospectives and contexts) one run works through.</summary>
    public const int MaxUnitsPerRun = 1_000;

    /// <summary>The families a completed pass makes ready.</summary>
    public static readonly IReadOnlyCollection<AggregateFamily> Families = [AggregateFamily.LearningEvidence];

    private const int PageSize = 50;

    private const int LinkPageSize = 100;

    // Pages, empty ones included, read for the first counted row of a context with no saved state.
    private const int MaxContextPages = 20;

    /// <summary>
    /// How far before its pass began a doubt about a learning is still kept by the pass (it may not have seen what
    /// raised it): the clock skew allowed between hosts, as the digest's settle time allows.
    /// </summary>
    public static readonly TimeSpan ClockMargin = Quorix.Application.Features.ReplayAcceptedWrite.ReplayAcceptedWriteHandler.AbandonAfter;

    // Steps within one learning; the sub-position is an index into DerivedFrom, or the page token of the step's list.
    private const int Proposed = 0;
    private const int Supporting = 1;
    private const int Contradicting = 2;
    private const int Contexts = 3;
    private const int Done = 4;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildLearningAggregates request, CancellationToken cancellationToken)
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
                Page<QxId> page = await learnings.ListLearningIdsAsync(PageSize, at.Page, cancellationToken);
                budget.TrySpend();
                foreach (QxId learningId in page.Items.OrderBy(i => i.ToString(), StringComparer.Ordinal))
                {
                    string id = learningId.ToString();
                    if (at.Learning is { } current && string.CompareOrdinal(id, current) < 0)
                    {
                        continue;
                    }

                    if (at.Learning != id)
                    {
                        at = at with { Learning = id, Step = Proposed, Sub = null, Conflicted = false };
                    }

                    try
                    {
                        at = await RebuildAsync(learningId, at, pass, budget, cancellationToken);
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        // Whatever this pass recorded of the learning is not proof of anything: it reads as unverified
                        // (whatever an earlier pass found), and the pass makes no family ready, so the next one tries again.
                        LogLearningFailed(logger, learningId, exception);
                        await evidence.MarkInconsistentAsync(learningId, timeProvider.GetUtcNow(), cancellationToken);
                        await readiness.RecordPassFailureAsync(Job, pass, cancellationToken);
                        at = at with { Step = Done, Sub = null };
                    }

                    if (at.Step < Done)
                    {
                        // Out of budget inside this learning: the next run resumes at the saved step.
                        await checkpoints.SaveAsync(Job, at.Encode(), saved?.Version, cancellationToken);
                        return QxResult.Success(new JobRun(processed, Finished: false));
                    }

                    processed++;
                }

                if (page.ContinuationToken is null)
                {
                    break;
                }

                at = at with { Page = page.ContinuationToken, Learning = null, Step = Proposed, Sub = null, Conflicted = false };
                if (budget.Spent)
                {
                    await checkpoints.SaveAsync(Job, at.Encode(), saved?.Version, cancellationToken);
                    return QxResult.Success(new JobRun(processed, Finished: false));
                }
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the learning it stopped in is resumed at its last saved step.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, at.Encode(), saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, null, saved?.Version, cancellationToken);
        if (result.Status == ConditionalWriteStatus.Updated && !await readiness.FinishPassAsync(Job, pass, Families, cancellationToken))
        {
            // An item failed in this pass (logged as it did), or a reset began: the families stay closed, and the next
            // run starts a new pass that tries every item again.
            LogPassNotProved(logger, pass.Id);
        }

        return QxResult.Success(new JobRun(processed, result.Status == ConditionalWriteStatus.Updated));
    }

    // Works through the learning from the saved step until it is done or the budget runs out.
    private async Task<Position> RebuildAsync(QxId learningId, Position at, RebuildPass pass, Budget budget, CancellationToken cancellationToken)
    {
        if (await learnings.GetAsync(learningId, cancellationToken) is not { } learning)
        {
            return at with { Step = Done, Sub = null };
        }

        NodeRef from = new(NodeType.Learning, learningId);
        if (at.Step == Proposed)
        {
            // A proposal's own retrospectives are recorded by its projection even where no link edge was written.
            int next = int.Parse(at.Sub ?? "0", NumberStyles.None, CultureInfo.InvariantCulture);
            for (; next < learning.DerivedFrom.Length; next++)
            {
                if (!budget.TrySpend())
                {
                    return at with { Sub = next.ToString(CultureInfo.InvariantCulture) };
                }

                at = at with { Conflicted = at.Conflicted | !await RecordAsync(learning, from, learning.DerivedFrom[next], EdgeType.DerivedFrom, cancellationToken) };
            }

            at = at with { Step = Supporting, Sub = null };
        }

        foreach ((int step, EdgeType stance) in new[] { (Supporting, EdgeType.DerivedFrom), (Contradicting, EdgeType.ContradictedBy) })
        {
            if (at.Step != step)
            {
                continue;
            }

            string? token = at.Sub;
            do
            {
                // A unit per page read, an empty one too, then one per link.
                if (!budget.TrySpend())
                {
                    return at with { Sub = token };
                }

                Page<Edge> page = await edges.ListOutgoingAsync(from, stance, LinkPageSize, token, cancellationToken);
                foreach (Edge edge in page.Items.Where(e => e.To.Type == NodeType.Retrospective))
                {
                    budget.TrySpend();
                    at = at with { Conflicted = at.Conflicted | !await RecordAsync(learning, from, edge.To.Id, stance, cancellationToken) };
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
            at = at with { Step = step + 1, Sub = null };
        }

        if (at.Step == Contexts)
        {
            if (at.Conflicted)
            {
                // Stored evidence disagrees with itself: leave the saved states as they are, and keep the learning
                // unverified until operators resolve it (the alert was raised for each conflicting retrospective). The
                // pass could not verify it, so it proves nothing: the family opens only once a pass verifies every
                // learning, after the conflict is resolved.
                await evidence.MarkInconsistentAsync(learning.Id, timeProvider.GetUtcNow(), cancellationToken);
                await readiness.RecordPassFailureAsync(Job, pass, cancellationToken);
                return at with { Step = Done, Sub = null };
            }

            // Marked complete first, then every context refreshed. From the mark on, each link refreshes (and saves) its
            // own context's state, and a link's decision is recorded before it reads the mark: so a link that read the
            // learning as incomplete recorded its tally before the mark, and the listing below, read after it, finds
            // that context. Marked again on every resumption, so a doubt raised since (by a link found conflicting
            // while this pass ran, which this pass may not have seen) stops the refresh and is kept, and fails the pass:
            // the learning is not verified, so the pass proves nothing and the next one tries it again. Marked in the
            // epoch the pass began in, so a reset that cleared the tallies since leaves the mark vouching for nothing.
            if (!await evidence.MarkConsistentAsync(learning.Id, pass.StartedAt - ClockMargin, pass.Epoch, cancellationToken))
            {
                LogVerificationRefused(logger, learning.Id, pass.Id);
                await readiness.RecordPassFailureAsync(Job, pass, cancellationToken);
                return at with { Step = Done, Sub = null };
            }

            string? token = at.Sub;
            if (token is null)
            {
                // The learning's own context first: it is always refreshed, whether or not it has evidence yet.
                if (!budget.TrySpend())
                {
                    return at;
                }

                Refreshed(await states.RefreshAsync(learning, learning.Context, cancellationToken));
            }

            do
            {
                // A unit per page read, an empty one too, then one per context.
                if (!budget.TrySpend())
                {
                    return at with { Sub = token ?? string.Empty };
                }

                Page<string> page = await evidence.ListContextsAsync(learning.Id, LinkPageSize, string.IsNullOrEmpty(token) ? null : token, cancellationToken);
                foreach (string hash in page.Items.Where(h => h != learning.Context.Hash))
                {
                    budget.TrySpend();
                    if (await ContextOfAsync(learning.Id, hash, cancellationToken) is { } context)
                    {
                        Refreshed(await states.RefreshAsync(learning, context, cancellationToken));
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        return at with { Step = Done, Sub = null };
    }

    // A state that could not be saved fails the learning: the run marks it in doubt and the next pass tries again.
    private static void Refreshed(QxResult<LearningContextState> state)
    {
        if (!state.IsSuccess)
        {
            throw new InvalidOperationException($"A learning state could not be refreshed: {state.Error!.Message}");
        }
    }

    // Records one linked retrospective's decision; false when the link conflicts with another of the learning's links.
    private async Task<bool> RecordAsync(Learning learning, NodeRef from, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken)
    {
        if (await content.GetRetrospectiveAsync(retrospectiveId, cancellationToken) is not { } retrospective)
        {
            return true;
        }

        NodeRef to = new(NodeType.Retrospective, retrospectiveId);
        EdgeType opposite = stance == EdgeType.DerivedFrom ? EdgeType.ContradictedBy : EdgeType.DerivedFrom;
        bool conflicting = (stance == EdgeType.ContradictedBy && learning.DerivedFrom.Contains(retrospectiveId))
            || await edges.GetAsync(opposite, from, to, cancellationToken) is not null;
        if (conflicting)
        {
            // Persisted at once, not only when the walk reaches the contexts: readers treat the learning as unverified
            // from here on, even if this pass stops before it gets there.
            states.ReportInconsistent(learning, retrospective);
            await evidence.MarkInconsistentAsync(learning.Id, timeProvider.GetUtcNow(), cancellationToken);
            return false;
        }

        // A decision already recorded with the other stance is reported (event 3001) by the service itself.
        return (await states.RecordDecisionAsync(learning, retrospective, stance, cancellationToken)).IsSuccess;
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
                throw new InvalidOperationException($"No counted row of context {hash} of learning {learningId} was found in {MaxContextPages} pages; the learning is tried again by the next pass.");
            }

            if (counted.Count > 0 && await content.GetRetrospectiveAsync(counted[0].RetrospectiveId, cancellationToken) is { } retrospective)
            {
                return retrospective.Context;
            }
        }

        return null;
    }

    [LoggerMessage(EventId = 3030, Level = LogLevel.Warning, Message = "Learning aggregates rebuild: pass {Pass} completed but proved nothing (an item failed in it, or a reset began); its families stay closed and the next run starts a new pass.")]
    private static partial void LogPassNotProved(ILogger logger, string pass);

    [LoggerMessage(EventId = 3033, Level = LogLevel.Warning, Message = "Learning aggregates rebuild: learning {LearningId} was found in doubt since pass {Pass} began, so the pass could not verify it; the pass proves nothing and the next one tries it again.")]
    private static partial void LogVerificationRefused(ILogger logger, QxId learningId, string pass);

    [LoggerMessage(EventId = 3024, Level = LogLevel.Error, Message = "Learning aggregates rebuild: learning {LearningId} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogLearningFailed(ILogger logger, QxId learningId, Exception exception);

    // Where the pass is: the learning-list page, the learning within it, its step, the step's sub-position, and whether
    // a conflicting link was found in the learning so far.
    private sealed record Position(string Pass, string? Page, string? Learning, int Step, string? Sub, bool Conflicted)
    {
        public string Encode() =>
            JobPosition.Encode(Pass, Page, Learning, Step.ToString(CultureInfo.InvariantCulture), Sub, Conflicted ? "1" : null);

        // A position saved in another pass (the aggregates were dropped, or the last pass finished) is not resumed.
        public static Position Resume(RebuildPass pass, string? saved) =>
            JobPosition.Decode(saved, 6) is { } p
                && p[0] == pass.Id
                && int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out int resumed)
                ? new Position(pass.Id, p[1], p[2], resumed, p[4], p[5] is not null)
                : new Position(pass.Id, null, null, Proposed, null, false);
    }
}
