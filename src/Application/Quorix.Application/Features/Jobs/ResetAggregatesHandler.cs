// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Aggregates;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

public sealed partial class ResetAggregatesHandler(IAggregateReadinessStore readiness, TimeProvider timeProvider, ILogger<ResetAggregatesHandler> logger)
    : IRequestHandler<ResetAggregates, QxResult<JobRun>>
{
    /// <summary>
    /// How long after the families are closed the aggregates are cleared: past the readiness cache of every reader, with
    /// a minute more for a request that read a cached answer just before it expired and is still running.
    /// </summary>
    public static readonly TimeSpan Hold = AggregateReadiness.CacheFor + TimeSpan.FromMinutes(1);

    public async Task<QxResult<JobRun>> HandleAsync(ResetAggregates request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset began = await readiness.BeginResetAsync(now, cancellationToken);
        if (now - began < Hold)
        {
            // Measured on this job's clock both times, so host clock skew does not shorten it.
            LogWaiting(logger, began + Hold);
            return QxResult.Success(new JobRun(0, Finished: false));
        }

        if (!await readiness.ClearAggregatesAsync(cancellationToken))
        {
            LogClearing(logger);
            return QxResult.Success(new JobRun(0, Finished: false));
        }

        await readiness.EndResetAsync(cancellationToken);
        return QxResult.Success(new JobRun(1, Finished: true));
    }

    [LoggerMessage(EventId = 3031, Level = LogLevel.Information, Message = "Aggregates reset: every family is closed; the aggregates are cleared by a run at or after {ClearAt}. Run the job again then.")]
    private static partial void LogWaiting(ILogger logger, DateTimeOffset clearAt);

    [LoggerMessage(EventId = 3032, Level = LogLevel.Information, Message = "Aggregates reset: the storage service is still deleting the aggregates. Run the job again in a minute.")]
    private static partial void LogClearing(ILogger logger);
}
