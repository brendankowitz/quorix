// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scans every recorded enforcement action and lists the original ones. A row it inserts counts as listed when the
/// action started, so past weeks show at once.
/// </summary>
public sealed partial class RebuildEnforcementListHandler(
    IEnforcementStore enforcement,
    EnforcementLister lister,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildEnforcementListHandler> logger)
    : IRequestHandler<RebuildEnforcementList, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "enforcement-list-rebuild";

    /// <summary>The most enforcement actions one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most storage list pages one run reads, empty ones included.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildEnforcementList request, CancellationToken cancellationToken)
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
                Page<StoredEnforcementAction> page = await enforcement.ListAllAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
                foreach ((string row, EnforcementAction? action) in page.Items)
                {
                    examined++;
                    if (action is null)
                    {
                        LogActionFailed(logger, row, exception: null);
                        continue;
                    }

                    if (action.Supersedes is not null)
                    {
                        continue;
                    }

                    try
                    {
                        await lister.ListAsync(action, authorId: null, action.StartsAt, cancellationToken);
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogActionFailed(logger, row, exception);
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

    [LoggerMessage(EventId = 3121, Level = LogLevel.Error, Message = "Enforcement ledger rebuild: action {Action} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogActionFailed(ILogger logger, string action, Exception? exception);
}
