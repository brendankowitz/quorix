// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scans every recorded enforcement action and lists the original ones. A row it inserts is dated by storage
/// like any other, so it shows once the week of the rebuild has closed, and a rebuild changes no page before then.
/// </summary>
public sealed partial class RebuildEnforcementListHandler(
    IEnforcementStore enforcement,
    IEnforcementListStore list,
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
        VersionToken? version = saved?.Version;
        int examined = 0;
        int pages = 0;
        do
        {
            pages++;
            Page<StoredEnforcementAction> page = await enforcement.ListAllAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
            foreach (StoredEnforcementAction stored in page.Items)
            {
                examined++;
                if (await EntryAsync(stored, cancellationToken) is { } entry)
                {
                    // Outside the item's own checks: a write that fails, however it fails, says nothing about the
                    // action, so it stops the run and the page is read again next time.
                    await list.TryAddAsync(entry, cancellationToken);
                }
            }

            token = page.ContinuationToken;
            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, version, cancellationToken);
            if (result.Status != ConditionalWriteStatus.Updated)
            {
                // Another run moved the position; it goes on from there.
                return QxResult.Success(new JobRun(examined, false));
            }

            version = result.Version;
        }
        while (token is not null && examined < MaxPerRun && pages < MaxPagesPerRun);

        return QxResult.Success(new JobRun(examined, token is null));
    }

    // Null for an action that is not listed: one that supersedes another, or one that cannot be read, which is logged.
    private async Task<EnforcementListEntry?> EntryAsync(StoredEnforcementAction stored, CancellationToken cancellationToken)
    {
        if (stored.Action is not { } action)
        {
            LogActionFailed(logger, stored.Row, "unreadable row");
            return null;
        }

        if (action.Supersedes is not null)
        {
            return null;
        }

        try
        {
            return await lister.EntryAsync(action, authorId: null, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogActionFailed(logger, stored.Row, exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(EventId = 3121, Level = LogLevel.Error, Message = "Enforcement ledger rebuild: action {Action} failed on its own data ({Failure}); skipped, the rebuild goes on.")]
    private static partial void LogActionFailed(ILogger logger, string action, string failure);
}
