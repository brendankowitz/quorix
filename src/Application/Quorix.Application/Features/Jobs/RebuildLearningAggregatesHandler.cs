// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Learnings;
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
    LearningStateService states,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildLearningAggregatesHandler> logger)
    : IRequestHandler<RebuildLearningAggregates, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "learning-aggregates-rebuild";

    /// <summary>The most learnings one run looks at.</summary>
    public const int MaxPerRun = 200;

    private const int PageSize = 50;

    private const int LinkPageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildLearningAggregates request, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        int rebuilt = 0;
        int examined = 0;
        try
        {
            do
            {
                Page<QxId> page = await learnings.ListLearningIdsAsync(PageSize, token, cancellationToken);
                foreach (QxId learningId in page.Items)
                {
                    examined++;
                    try
                    {
                        if (await RebuildAsync(learningId, cancellationToken))
                        {
                            rebuilt++;
                        }
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogLearningFailed(logger, learningId, exception);
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null && examined < MaxPerRun);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(rebuilt, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    // True when every decision was recorded and every state refreshed; a learning whose evidence disagrees with itself
    // in storage is alerted on (LearningStateService logs 3001) and left as it is.
    private async Task<bool> RebuildAsync(QxId learningId, CancellationToken cancellationToken)
    {
        if (await learnings.GetAsync(learningId, cancellationToken) is not { } learning)
        {
            return false;
        }

        Dictionary<string, Context> touched = new(StringComparer.Ordinal) { [learning.Context.Hash] = learning.Context };
        HashSet<QxId> recorded = [];
        bool complete = true;
        NodeRef from = new(NodeType.Learning, learningId);
        foreach (EdgeType stance in new[] { EdgeType.DerivedFrom, EdgeType.ContradictedBy })
        {
            string? links = null;
            do
            {
                Page<Edge> page = await edges.ListOutgoingAsync(from, stance, LinkPageSize, links, cancellationToken);
                foreach (Edge edge in page.Items.Where(e => e.To.Type == NodeType.Retrospective))
                {
                    complete &= await RecordAsync(learning, edge.To.Id, stance, recorded, touched, cancellationToken);
                }

                links = page.ContinuationToken;
            }
            while (links is not null);
        }

        // A proposal's own retrospectives are recorded by its projection even where no link edge was written.
        foreach (QxId retrospectiveId in learning.DerivedFrom)
        {
            complete &= await RecordAsync(learning, retrospectiveId, EdgeType.DerivedFrom, recorded, touched, cancellationToken);
        }

        foreach (Context context in touched.Values)
        {
            complete &= (await states.RefreshAsync(learning, context, cancellationToken)).IsSuccess;
        }

        return complete;
    }

    private async Task<bool> RecordAsync(
        Learning learning, QxId retrospectiveId, EdgeType stance, HashSet<QxId> recorded, Dictionary<string, Context> touched, CancellationToken cancellationToken)
    {
        if (!recorded.Add(retrospectiveId) || await content.GetRetrospectiveAsync(retrospectiveId, cancellationToken) is not { } retrospective)
        {
            return true;
        }

        QxResult<Context> decided = await states.RecordDecisionAsync(learning, retrospective, stance, cancellationToken);
        if (!decided.IsSuccess)
        {
            return false;
        }

        touched.TryAdd(decided.Value.Hash, decided.Value);
        return true;
    }

    [LoggerMessage(EventId = 3024, Level = LogLevel.Error, Message = "Learning aggregates rebuild: learning {LearningId} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogLearningFailed(ILogger logger, QxId learningId, Exception exception);
}
