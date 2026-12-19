// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.DataLayer.AzureStorage;

namespace Quorix.Workers.Jobs;

/// <summary>
/// Runs one job and maps it to the process exit code: 0 when it ran (also when it stopped at its bound with more
/// left, which the next run continues), 1 when it failed, 2 for an unknown job or argument. Storage is
/// initialized once first; a job that cannot reach storage fails, and the platform's retry policy runs it again.
/// </summary>
public sealed partial class JobRunner(ILifetimeScope scope, ScopedMessageDispatcher dispatcher, ILogger<JobRunner> logger)
{
    public const int Succeeded = 0;
    public const int Failed = 1;
    public const int Usage = 2;

    public async Task<int> RunAsync(string name, string? argument, CancellationToken cancellationToken)
    {
        IRequest<QxResult<JobRun>>? request = WorkerJobs.Parse(name, argument, out string? usage);
        if (request is null)
        {
            LogUsage(logger, usage!);
            return Usage;
        }

        try
        {
            if (scope.TryResolve(out AzureStorageInitializer? initializer))
            {
                await initializer.InitializeAsync(cancellationToken);
            }

            QxResult<JobRun> result = await dispatcher.SendAsync(request, cancellationToken);
            if (!result.IsSuccess)
            {
                LogRefused(logger, name, result.Error!.Code);
                return Failed;
            }

            LogRan(logger, name, result.Value.Processed, result.Value.Finished);
            return Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, name, exception);
            return Failed;
        }
    }

    [LoggerMessage(EventId = 4020, Level = LogLevel.Information, Message = "Job {Job} processed {Processed} (finished: {Finished}).")]
    private static partial void LogRan(ILogger logger, string job, int processed, bool finished);

    [LoggerMessage(EventId = 4021, Level = LogLevel.Error, Message = "Job {Job} was refused with {Code}.")]
    private static partial void LogRefused(ILogger logger, string job, string code);

    [LoggerMessage(EventId = 4022, Level = LogLevel.Error, Message = "Job {Job} failed.")]
    private static partial void LogFailed(ILogger logger, string job, Exception exception);

    [LoggerMessage(EventId = 4023, Level = LogLevel.Error, Message = "{Usage}")]
    private static partial void LogUsage(ILogger logger, string usage);
}
