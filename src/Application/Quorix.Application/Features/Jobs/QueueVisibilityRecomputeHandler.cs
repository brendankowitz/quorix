// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>Marks the subject with no cause, then queues its walk for that obligation.</summary>
public sealed class QueueVisibilityRecomputeHandler(IVisibilityOutbox outbox, IVisibilityQueue queue, TimeProvider timeProvider)
    : IRequestHandler<QueueVisibilityRecompute, QxResult<JobRun>>
{
    public async Task<QxResult<JobRun>> HandleAsync(QueueVisibilityRecompute request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Subject.Type is not (NodeType.Agent or NodeType.Owner))
        {
            return QxResult.Failure<JobRun>(QxError.Invalid("subject", "Name an agent or an owner."));
        }

        VisibilityMark mark = await outbox.MarkAsync(request.Subject, null, true, timeProvider.GetUtcNow(), cancellationToken);
        await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
        return QxResult.Success(new JobRun(1, true));
    }
}
