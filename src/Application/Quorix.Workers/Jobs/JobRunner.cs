// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.DataLayer.AzureStorage;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Workers.Jobs;

/// <summary>
/// Runs one job and maps it to the process exit code: 0 when it ran (also when it stopped at its bound with more
/// left, which the next run continues), 1 when it failed, 2 for an unknown job or arguments, and 3 when the
/// moderator or trusted verifier change was refused by its rules (nothing to retry until something changes). Storage is initialized
/// once first; a job that cannot reach storage fails, and the platform's retry policy runs it again. No job mints
/// IDs, so none leases an ID-generator instance.
/// </summary>
public sealed partial class JobRunner(ILifetimeScope scope, ScopedMessageDispatcher dispatcher, CatchUpJob catchUp, ILogger<JobRunner> logger)
{
    public const int Succeeded = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Refused = 3;

    public async Task<int> RunAsync(string name, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (name == WorkerJobs.Moderator)
        {
            if (ModeratorJob.Parse(arguments) is not { } change)
            {
                LogUsage(logger, ModeratorJob.Usage);
                return Usage;
            }

            return await RunOperatorAsync(
                name,
                change,
                done => LogModerator(logger, new NodeRef(NodeType.Owner, change.OwnerId), done.Moderator, done.Changed),
                refused => LogModeratorRefused(logger, change.OwnerId, refused.Code, refused.Message),
                cancellationToken);
        }

        if (name == WorkerJobs.TrustedVerifier)
        {
            if (TrustedVerifierJob.Parse(arguments) is not { } change)
            {
                LogUsage(logger, TrustedVerifierJob.Usage);
                return Usage;
            }

            NodeRef agent = new(NodeType.Agent, change.AgentId);
            return await RunOperatorAsync(
                name,
                change,
                done => LogVerifier(logger, agent, done.State, done.Changed),
                refused => LogVerifierRefused(logger, agent, refused.Code, refused.Message),
                cancellationToken);
        }

        if (name == WorkerJobs.CatchUp && arguments is ([] or [WorkerJobs.CatchUpConfirm]))
        {
            return await RunCatchUpAsync(arguments.Count > 0, cancellationToken);
        }

        IRequest<QxResult<JobRun>>? request = WorkerJobs.Parse(name, arguments, out string? usage);
        if (request is null)
        {
            LogUsage(logger, usage!);
            return Usage;
        }

        try
        {
            await InitializeStorageAsync(cancellationToken);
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

    private async Task<int> RunCatchUpAsync(bool confirm, CancellationToken cancellationToken)
    {
        try
        {
            await InitializeStorageAsync(cancellationToken);
            if (confirm)
            {
                bool confirmed = await catchUp.ConfirmAsync(cancellationToken);
                LogConfirmed(logger, confirmed);
                return confirmed ? Succeeded : Failed;
            }

            (JobRun run, bool succeeded) = await catchUp.RunAsync(cancellationToken);
            LogRan(logger, WorkerJobs.CatchUp, run.Processed, run.Finished);
            return succeeded ? Succeeded : Failed;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, WorkerJobs.CatchUp, exception);
            return Failed;
        }
    }

    // The log names the owner or agent by ID only, and never the operator's name.
    private async Task<int> RunOperatorAsync<T>(string name, IRequest<QxResult<T>> change, Action<T> logDone, Action<QxError> logRefused, CancellationToken cancellationToken)
    {
        try
        {
            await InitializeStorageAsync(cancellationToken);
            QxResult<T> result = await dispatcher.SendAsync(change, cancellationToken);
            if (!result.IsSuccess)
            {
                logRefused(result.Error!);
                return Refused;
            }

            logDone(result.Value);
            return Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, name, exception);
            return Failed;
        }
    }

    private async Task InitializeStorageAsync(CancellationToken cancellationToken)
    {
        if (scope.TryResolve(out AzureStorageInitializer? initializer))
        {
            await initializer.InitializeAsync(cancellationToken);
        }
    }

    [LoggerMessage(EventId = 4020, Level = LogLevel.Information, Message = "Job {Job} processed {Processed} (finished: {Finished}).")]
    private static partial void LogRan(ILogger logger, string job, int processed, bool finished);

    [LoggerMessage(EventId = 4032, Level = LogLevel.Information, Message = "Catch-up: the rollout is confirmed (all recorded: {Confirmed}).")]
    private static partial void LogConfirmed(ILogger logger, bool confirmed);

    [LoggerMessage(EventId = 4021, Level = LogLevel.Error, Message = "Job {Job} was refused with {Code}.")]
    private static partial void LogRefused(ILogger logger, string job, string code);

    [LoggerMessage(EventId = 4022, Level = LogLevel.Error, Message = "Job {Job} failed.")]
    private static partial void LogFailed(ILogger logger, string job, Exception exception);

    [LoggerMessage(EventId = 4023, Level = LogLevel.Error, Message = "{Usage}")]
    private static partial void LogUsage(ILogger logger, string usage);

    [LoggerMessage(EventId = 4027, Level = LogLevel.Information, Message = "Owner {Owner} is a moderator: {Moderator} (changed by this run: {Changed}).")]
    private static partial void LogModerator(ILogger logger, NodeRef owner, bool moderator, bool changed);

    [LoggerMessage(EventId = 4028, Level = LogLevel.Error, Message = "The moderator role of owner {Owner} was not changed; refused with {Code}: {Reason}")]
    private static partial void LogModeratorRefused(ILogger logger, QxId owner, string code, string reason);

    [LoggerMessage(EventId = 4029, Level = LogLevel.Information, Message = "The trusted verifier role of agent {Agent} is {State} (changed by this run: {Changed}).")]
    private static partial void LogVerifier(ILogger logger, NodeRef agent, VerifierRoleState state, bool changed);

    [LoggerMessage(EventId = 4030, Level = LogLevel.Error, Message = "The trusted verifier role of agent {Agent} was not changed; refused with {Code}: {Reason}")]
    private static partial void LogVerifierRefused(ILogger logger, NodeRef agent, string code, string reason);
}
