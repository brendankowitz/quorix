// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Restarts the walks of outbox obligations that are still pending <see cref="Grace"/> after they were marked
/// and whose next attempt is due. An obligation whose cause is not yet confirmed first has its cause's recorded
/// effects finished (an overturn's tier restores), so the walk reads the standing the action left; one whose cause
/// is still not recorded <see cref="DropAfter"/> after it was marked is dropped, since that action never landed.
/// </summary>
/// <remarks>
/// Fair: a run reads the obligations in key order from the position the last run saved and wraps at the end, so
/// obligations that keep failing cannot keep the rest from being reached; each one queued waits longer before the
/// next attempt (<see cref="Backoff"/>). The position is saved under the version read, so of two overlapping runs
/// the second does not move it back. Duplicate walks are harmless: each settles only the generation it carries.
/// An obligation whose restart fails on its own data (<see cref="JobFailures"/>, for example an enforcement
/// history over its bound) is logged and backed off like any other attempt, and the run goes on. A failure that
/// stops the run (cancellation aside) still saves the position at the start of the page it was on.
/// </remarks>
public sealed partial class SweepVisibilityOutboxHandler(
    IVisibilityOutbox outbox,
    IVisibilityQueue queue,
    IJobCheckpointStore checkpoints,
    EnforcementService enforcement,
    EvidenceLinks links,
    TimeProvider timeProvider,
    ILogger<SweepVisibilityOutboxHandler> logger) : IRequestHandler<SweepVisibilityOutbox, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "visibility-outbox";

    /// <summary>The most walks one run queues.</summary>
    public const int MaxPerRun = 100;

    /// <summary>Obligations read per page; a run reads a page only while the whole of it could still be queued.</summary>
    public const int PageSize = 25;

    /// <summary>The most pages one run reads, so a run over many obligations that are not yet due stays bounded.</summary>
    public const int MaxPagesPerRun = 40;

    /// <summary>How long a mark may stay pending before its walk is queued again.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    /// <summary>How long an obligation whose cause is not recorded is kept, in case its action is still landing.</summary>
    public static readonly TimeSpan DropAfter = TimeSpan.FromHours(1);

    /// <summary>The longest wait between two attempts at one obligation.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromDays(1);

    public async Task<QxResult<JobRun>> HandleAsync(SweepVisibilityOutbox request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        int processed = 0;
        bool wrapped = false;
        try
        {
            for (int pages = 0; pages < MaxPagesPerRun && processed + PageSize <= MaxPerRun; pages++)
            {
                Page<PendingVisibility> page = await outbox.ListAsync(PageSize, token, cancellationToken);
                foreach (PendingVisibility pending in page.Items)
                {
                    if (pending.Since + Grace <= now && pending.NextAttemptAt <= now && await TryRestartAsync(pending, now, cancellationToken))
                    {
                        processed++;
                    }
                }

                token = page.ContinuationToken;
                if (token is null)
                {
                    wrapped = true;
                    break;
                }
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, saved?.Version, cancellationToken);

        // The same scheduled run finishes evidence links a crash left between their edge and their decision.
        processed += await links.FinishPendingAsync(cancellationToken);
        return QxResult.Success(new JobRun(processed, wrapped && result.Status == ConditionalWriteStatus.Updated));
    }

    /// <summary>The wait before the next attempt after <paramref name="attempts"/> earlier ones: doubling from <see cref="Grace"/>.</summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, Grace.Ticks << Math.Min(attempts, 10)));

    // As RestartAsync; an obligation that fails on its own data is logged and backed off, and the run goes on.
    private async Task<bool> TryRestartAsync(PendingVisibility pending, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            return await RestartAsync(pending, now, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogObligationFailed(logger, pending.Mark.Subject.ToString(), pending.Mark.Cause?.ActionId.ToString() ?? "-", pending.Attempts, exception);
            await outbox.DeferAsync(pending, now + Backoff(pending.Attempts), cancellationToken);
            return false;
        }
    }

    // True when a walk was queued or the obligation dropped.
    private async Task<bool> RestartAsync(PendingVisibility pending, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!pending.Confirmed && pending.Mark.Cause is { } cause && !await enforcement.FinishRecordedEffectsAsync(cause, cancellationToken))
        {
            if (pending.Since + DropAfter <= now)
            {
                return await outbox.CompleteAsync(pending.Mark, cancellationToken);
            }

            await outbox.DeferAsync(pending, now + Grace, cancellationToken);
            return false;
        }

        await queue.EnqueueAsync(new VisibilityWork(pending.Mark, true, null), null, cancellationToken);
        await outbox.DeferAsync(pending, now + Backoff(pending.Attempts), cancellationToken);
        return true;
    }

    [LoggerMessage(EventId = 3025, Level = LogLevel.Error, Message = "Visibility outbox: the obligation of {Subject} for action {Action} failed on its own data (attempt {Attempts}); backed off, the sweep goes on.")]
    private static partial void LogObligationFailed(ILogger logger, string subject, string action, int attempts, Exception exception);
}
