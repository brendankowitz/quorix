// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages the subject registry from the saved position, marks each subject with no cause and queues its walk for
/// that obligation, then saves the next position under the token it read. Of two overlapping runs the second save
/// fails and that run reports itself unfinished; the walks both queued are idempotent, and a lost one is restarted
/// by the outbox sweep. A subject that fails on its own data (<see cref="JobFailures"/>) is logged and skipped,
/// and the run goes on; a failure that stops the run still saves the position at the start of its page.
/// </summary>
public sealed partial class RebuildVisibilityHandler(
    IVisibilityOutbox outbox,
    IVisibilityQueue queue,
    IJobCheckpointStore checkpoints,
    TimeProvider timeProvider,
    ILogger<RebuildVisibilityHandler> logger)
    : IRequestHandler<RebuildVisibility, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "visibility-rebuild";

    /// <summary>The most subjects one run looks at (and so queues).</summary>
    public const int MaxPerRun = 1000;

    private const int PageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildVisibility request, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        int queued = 0;
        int examined = 0;
        try
        {
            do
            {
                Page<NodeRef> page = await outbox.ListSubjectsAsync(PageSize, token, cancellationToken);
                foreach (NodeRef subject in page.Items)
                {
                    examined++;
                    try
                    {
                        VisibilityMark mark = await outbox.MarkAsync(subject, null, true, timeProvider.GetUtcNow(), cancellationToken);
                        await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
                        queued++;
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogSubjectFailed(logger, subject.ToString(), exception);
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
        return QxResult.Success(new JobRun(queued, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    [LoggerMessage(EventId = 3022, Level = LogLevel.Error, Message = "Visibility rebuild: subject {Subject} failed on its own data; skipped, the rebuild goes on. Run visibility-recompute for it once fixed.")]
    private static partial void LogSubjectFailed(ILogger logger, string subject, Exception exception);
}
