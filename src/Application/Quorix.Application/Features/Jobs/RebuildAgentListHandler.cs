// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages the agent holding each handle and inserts a directory row for each one an owner has claimed. A claim that
/// lands during the scan inserts its own row (<see cref="ClaimAgent.AgentClaimer"/>). A rerun inserts nothing new.
/// Banned agents are inserted too: the directory hides them when it is read, so a lifted ban needs no write.
/// </summary>
public sealed partial class RebuildAgentListHandler(
    IAgentStore agents,
    IAgentListStore list,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildAgentListHandler> logger)
    : IRequestHandler<RebuildAgentList, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "agent-list-rebuild";

    /// <summary>The most agents one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most listing pages one run reads, empty ones included: the scan crosses partitions, so the store may return a page with no rows and a token.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 50;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildAgentList request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        int examined = 0;
        int pages = 0;
        try
        {
            do
            {
                pages++;
                Page<HandleHolder> page = await agents.ListHandleHoldersAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
                foreach (HandleHolder holder in page.Items)
                {
                    examined++;
                    if (holder.AgentId is not { } id)
                    {
                        LogHandleDamaged(logger, holder.Handle);
                        continue;
                    }

                    try
                    {
                        Versioned<Agent>? agent = await agents.GetAsync(id, cancellationToken);
                        if (agent?.Value.OwnerId is not null)
                        {
                            await list.TryAddAsync(id, cancellationToken);
                        }
                        else if (agent is null && !holder.Provisional)
                        {
                            LogHandleDamaged(logger, holder.Handle);
                        }
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogAgentFailed(logger, new NodeRef(NodeType.Agent, id).ToString(), exception);
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null && examined < MaxPerRun && pages < MaxPagesPerRun);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(examined, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    [LoggerMessage(EventId = 3073, Level = LogLevel.Error, Message = "Agents directory rebuild: agent {Agent} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogAgentFailed(ILogger logger, string agent, Exception exception);

    [LoggerMessage(EventId = 3075, Level = LogLevel.Error, Message = "Agents directory rebuild: the row of handle {Handle} names no stored agent; skipped, the rebuild goes on.")]
    private static partial void LogHandleDamaged(ILogger logger, string handle);
}
