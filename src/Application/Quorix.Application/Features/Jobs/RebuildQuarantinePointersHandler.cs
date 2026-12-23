// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages every enforcement action from the saved position and inserts a pointer for each content quarantine
/// and each moderator's content removal started in the last 30 days whose node still exists. A missing pointer is inserted; an existing one is left
/// alone. The scan does not delete rows, so a publish that lands during the run keeps its own pointer.
/// </summary>
public sealed partial class RebuildQuarantinePointersHandler(
    IEnforcementStore enforcement,
    IContentQuarantineStore quarantines,
    ContentAuthors authors,
    IJobCheckpointStore checkpoints,
    TimeProvider timeProvider,
    ILogger<RebuildQuarantinePointersHandler> logger)
    : IRequestHandler<RebuildQuarantinePointers, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "quarantine-pointer-rebuild";

    /// <summary>The most enforcement actions one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most storage list pages one run reads, empty ones included.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildQuarantinePointers request, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset notBefore = now - SanctionPolicy.AppealWindow;
        int examined = 0;
        int inserted = 0;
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

                    try
                    {
                        if (await TryInsertAsync(action, now, notBefore, cancellationToken))
                        {
                            inserted++;
                        }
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
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(inserted, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    private async Task<bool> TryInsertAsync(EnforcementAction action, DateTimeOffset now, DateTimeOffset notBefore, CancellationToken cancellationToken)
    {
        if (action.Step is not (SanctionStep.ContentQuarantine or SanctionStep.ContentRemoval)
            || action.Supersedes is not null
            || action.StartsAt < notBefore
            || action.Subject.Type is not (NodeType.Strategy or NodeType.Thesis or NodeType.Critique or NodeType.Retrospective or NodeType.Learning or NodeType.Instrument))
        {
            return false;
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, action.Subject, cancellationToken);
        if (ContentQuarantineLinks.Current(history, action.Id) is not { } current || ContentQuarantineLinks.WasWithdrawn(action, current))
        {
            return false;
        }

        if (await authors.ReadAsync(action.Subject, cancellationToken) is not { } author)
        {
            return false;
        }

        WriteOutcome outcome = await quarantines.TryAddAsync(new ContentQuarantinePointer(author, action.Id, action.Subject, action.StartsAt), cancellationToken);
        if (outcome == WriteOutcome.Conflict)
        {
            throw new InvalidOperationException($"The quarantine pointer for {action.Id} already names a different action.");
        }

        return outcome == WriteOutcome.Created;
    }

    [LoggerMessage(EventId = 3050, Level = LogLevel.Error, Message = "Quarantine-pointer rebuild: action {Action} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogActionFailed(ILogger logger, string action, Exception? exception);
}
