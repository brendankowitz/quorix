// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages the subject registry from the saved position, marks each subject with no cause and queues its walk for
/// that obligation, then saves the next position under the token it read. Of two overlapping runs the second save
/// fails and that run reports itself unfinished; the walks both queued are idempotent, and a lost one is restarted
/// by the outbox sweep.
/// </summary>
public sealed class RebuildVisibilityHandler(IVisibilityOutbox outbox, IVisibilityQueue queue, IJobCheckpointStore checkpoints, TimeProvider timeProvider)
    : IRequestHandler<RebuildVisibility, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "visibility-rebuild";

    /// <summary>The most subjects one run queues.</summary>
    public const int MaxPerRun = 1000;

    private const int PageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildVisibility request, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        int queued = 0;
        do
        {
            Page<NodeRef> page = await outbox.ListSubjectsAsync(PageSize, token, cancellationToken);
            foreach (NodeRef subject in page.Items)
            {
                VisibilityMark mark = await outbox.MarkAsync(subject, null, true, timeProvider.GetUtcNow(), cancellationToken);
                await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
                queued++;
            }

            token = page.ContinuationToken;
        }
        while (token is not null && queued < MaxPerRun);

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(queued, token is null && result.Status == ConditionalWriteStatus.Updated));
    }
}
