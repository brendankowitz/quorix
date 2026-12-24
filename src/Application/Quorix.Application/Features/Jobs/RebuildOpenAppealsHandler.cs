// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>Goes through every enforcement action and lists each appeal that is still open. See <see cref="RebuildOpenAppeals"/>.</summary>
public sealed partial class RebuildOpenAppealsHandler(
    IEnforcementStore enforcement,
    OpenAppeals appeals,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildOpenAppealsHandler> logger)
    : IRequestHandler<RebuildOpenAppeals, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "open-appeals-rebuild";

    /// <summary>The most enforcement actions one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most storage list pages one run reads, empty ones included.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildOpenAppeals request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        VersionToken? version = saved?.Version;
        int examined = 0;
        int listed = 0;
        int pages = 0;
        do
        {
            pages++;
            Page<StoredEnforcementAction> page = await enforcement.ListAllAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
            foreach (StoredEnforcementAction stored in page.Items)
            {
                examined++;
                if (stored.Action is not { } action)
                {
                    LogActionFailed(logger, stored.Row);
                }
                else if (action.Appeal == AppealState.Requested && await MayBeOpenAsync(action, cancellationToken))
                {
                    // A write that fails says nothing about the action, so it stops the run and the page is read again next time.
                    await appeals.AddAsync(action.Subject, action.Id, cancellationToken);
                    listed++;
                }
            }

            token = page.ContinuationToken;
            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, version, cancellationToken);
            if (result.Status != ConditionalWriteStatus.Updated)
            {
                // Another run moved the position; it goes on from there.
                return QxResult.Success(new JobRun(listed, false));
            }

            version = result.Version;
        }
        while (token is not null && examined < MaxPerRun && pages < MaxPagesPerRun);

        return QxResult.Success(new JobRun(listed, token is null));
    }

    // One that its history lacks, or whose history does not read, is listed too: the list checks it at every read, tells moderators that it exists and
    // shows it once it is repaired. Skipped here, it would never be listed.
    private async Task<bool> MayBeOpenAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, action.Subject, cancellationToken);
            return history.Any(a => a.Id == action.Id) ? OpenAppeals.IsOpen(history, action) : !history.Any(a => a.Supersedes == action.Id);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            return true;
        }
    }

    [LoggerMessage(EventId = 3160, Level = LogLevel.Error, Message = "Open appeals rebuild: action {Action} failed on its own data (unreadable row); skipped, the rebuild goes on.")]
    private static partial void LogActionFailed(ILogger logger, string action);
}
