// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Queues a walk for each outbox entry older than <see cref="Grace"/>. Two overlapping runs may queue the same
/// walk twice; walks are idempotent, and only the one carrying the entry's current token settles it.
/// </summary>
/// <remarks>
/// A walk still running after <see cref="Grace"/> (a large owner) is queued again by each run until it settles,
/// so a slow walk costs a duplicate per run, never a lost one.
/// </remarks>
public sealed class SweepVisibilityOutboxHandler(IVisibilityOutbox outbox, IVisibilityQueue queue, TimeProvider timeProvider)
    : IRequestHandler<SweepVisibilityOutbox, QxResult<JobRun>>
{
    /// <summary>How long a mark may stay pending before its walk is queued again.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    /// <summary>The most entries one run queues.</summary>
    public const int MaxPerRun = 100;

    public async Task<QxResult<JobRun>> HandleAsync(SweepVisibilityOutbox request, CancellationToken cancellationToken)
    {
        IReadOnlyList<PendingVisibility> pending = await outbox.ListAsync(timeProvider.GetUtcNow() - Grace, MaxPerRun + 1, cancellationToken);
        int queued = 0;
        foreach (PendingVisibility entry in pending.Take(MaxPerRun))
        {
            await queue.EnqueueAsync(VisibilityWork.Start(entry.Subject, entry.Version), null, cancellationToken);
            queued++;
        }

        return QxResult.Success(new JobRun(queued, pending.Count <= MaxPerRun));
    }
}
