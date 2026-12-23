// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages every learning head and inserts a listing row when one is absent. A publish that lands during
/// the scan inserts its own row, so the rebuild and the projector agree. A rerun inserts nothing new.
/// </summary>
public sealed partial class RebuildLearningListHandler(
    ILearningStore learnings,
    ILearningListStore list,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildLearningListHandler> logger)
    : IRequestHandler<RebuildLearningList, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "learning-list-rebuild";

    /// <summary>The most learnings one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>
    /// The most storage list pages one run reads, empty ones included. A sparse scan can return an empty
    /// page with a token, and those pages never increase <see cref="MaxPerRun"/>.
    /// </summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 50;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildLearningList request, CancellationToken cancellationToken)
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
                Page<QxId> page = await learnings.ListLearningIdsAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
                foreach (QxId id in page.Items)
                {
                    examined++;
                    try
                    {
                        if (await learnings.GetAsync(id, cancellationToken) is { } learning)
                        {
                            WriteOutcome outcome = await list.TryAddAsync(LearningListEntry.From(learning), cancellationToken);
                            if (outcome == WriteOutcome.Conflict)
                            {
                                throw new InvalidOperationException($"The learnings list already holds a different row for {id}.");
                            }
                        }
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogLearningFailed(logger, id.ToString(), exception);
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
        return QxResult.Success(new JobRun(examined, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    [LoggerMessage(EventId = 3038, Level = LogLevel.Error, Message = "Learnings list rebuild: learning {Learning} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogLearningFailed(ILogger logger, string learning, Exception exception);
}
