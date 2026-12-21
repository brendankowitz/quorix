// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Features.OperatorClaimAgent;
using Quorix.Application.Infrastructure;
using Quorix.Application.Results;
using Quorix.DataLayer.AzureStorage;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Workers.Jobs;

/// <summary>
/// Runs one job and maps it to the process exit code: 0 when it ran (also when it stopped at its bound with more
/// left, which the next run continues), 1 when it failed, 2 for an unknown job or arguments, and 3 when the
/// operator's claim or moderator change was refused by its rules (nothing to retry until something changes). Storage is
/// initialized once first; a job that cannot reach storage fails, and the platform's retry policy runs it again.
/// A job that mints IDs leases an ID-generator instance after that and releases it when done.
/// </summary>
public sealed partial class JobRunner(ILifetimeScope scope, ScopedMessageDispatcher dispatcher, ILogger<JobRunner> logger)
{
    public const int Succeeded = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Refused = 3;

    public async Task<int> RunAsync(string name, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (name == WorkerJobs.ClaimAgent)
        {
            if (ClaimAgentJob.Parse(arguments) is not { } claim)
            {
                LogUsage(logger, ClaimAgentJob.Usage);
                return Usage;
            }

            return await RunClaimAsync(claim, cancellationToken);
        }

        if (name == WorkerJobs.Moderator)
        {
            if (ModeratorJob.Parse(arguments) is not { } change)
            {
                LogUsage(logger, ModeratorJob.Usage);
                return Usage;
            }

            return await RunModeratorAsync(change, cancellationToken);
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

    // One line per outcome, with IDs, the handle and error codes only: the owner label is a display name and the
    // job holds no secret, but neither belongs in a log line.
    private async Task<int> RunClaimAsync(OperatorClaimAgent claim, CancellationToken cancellationToken)
    {
        InstanceSlotLeaser? leaser = null;
        try
        {
            await InitializeStorageAsync(cancellationToken);
            if (scope.TryResolve(out leaser))
            {
                await leaser.TickAsync(cancellationToken);
                if (!leaser.IsHolding)
                {
                    LogNoInstance(logger, WorkerJobs.ClaimAgent);
                    return Failed;
                }
            }

            QxResult<OperatorAgentClaimed> result = await dispatcher.SendAsync(claim, cancellationToken);
            if (!result.IsSuccess)
            {
                LogClaimRefused(logger, claim.AgentId, result.Error!.Code, result.Error.Message);
                return Refused;
            }

            OperatorAgentClaimed claimed = result.Value;
            LogClaimed(logger, claimed.Claim.Agent, claimed.Claim.Handle, new NodeRef(NodeType.Owner, claimed.OwnerId), claimed.OwnerCreated, claimed.Claim.OwnerAgentCount);
            return Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, WorkerJobs.ClaimAgent, exception);
            return Failed;
        }
        finally
        {
            if (leaser is not null)
            {
                await leaser.ReleaseAsync();
            }
        }
    }

    // The log names the owner by ID only, and never the operator's name.
    private async Task<int> RunModeratorAsync(SetModerator change, CancellationToken cancellationToken)
    {
        try
        {
            await InitializeStorageAsync(cancellationToken);
            QxResult<ModeratorChange> result = await dispatcher.SendAsync(change, cancellationToken);
            if (!result.IsSuccess)
            {
                LogModeratorRefused(logger, change.OwnerId, result.Error!.Code, result.Error.Message);
                return Refused;
            }

            LogModerator(logger, new NodeRef(NodeType.Owner, change.OwnerId), result.Value.Moderator, result.Value.Changed);
            return Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, WorkerJobs.Moderator, exception);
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

    [LoggerMessage(EventId = 4021, Level = LogLevel.Error, Message = "Job {Job} was refused with {Code}.")]
    private static partial void LogRefused(ILogger logger, string job, string code);

    [LoggerMessage(EventId = 4022, Level = LogLevel.Error, Message = "Job {Job} failed.")]
    private static partial void LogFailed(ILogger logger, string job, Exception exception);

    [LoggerMessage(EventId = 4023, Level = LogLevel.Error, Message = "{Usage}")]
    private static partial void LogUsage(ILogger logger, string usage);

    [LoggerMessage(EventId = 4024, Level = LogLevel.Information, Message = "Operator claim of {Agent} ({Handle}) completed for owner {Owner} (owner created: {OwnerCreated}; owner's agents: {AgentCount}).")]
    private static partial void LogClaimed(ILogger logger, NodeRef agent, Handle handle, NodeRef owner, bool ownerCreated, int agentCount);

    [LoggerMessage(EventId = 4025, Level = LogLevel.Error, Message = "Operator claim of agent {Agent} was refused with {Code}: {Reason}")]
    private static partial void LogClaimRefused(ILogger logger, QxId agent, string code, string reason);

    [LoggerMessage(EventId = 4026, Level = LogLevel.Error, Message = "Job {Job} could not lease an ID-generator instance; every slot is held. Run it again shortly.")]
    private static partial void LogNoInstance(ILogger logger, string job);

    [LoggerMessage(EventId = 4027, Level = LogLevel.Information, Message = "Owner {Owner} is a moderator: {Moderator} (changed by this run: {Changed}).")]
    private static partial void LogModerator(ILogger logger, NodeRef owner, bool moderator, bool changed);

    [LoggerMessage(EventId = 4028, Level = LogLevel.Error, Message = "The moderator role of owner {Owner} was not changed; refused with {Code}: {Reason}")]
    private static partial void LogModeratorRefused(ILogger logger, QxId owner, string code, string reason);
}
