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
/// Pages every stored strategy and inserts its listing rows. A strategy published during the scan gets its rows from
/// the projector. A rerun inserts nothing new. Hidden strategies are inserted too: the list decides what to show when
/// it is read, so a lifted ban needs no write.
/// </summary>
public sealed partial class RebuildStrategyListHandler(
    IStrategyStore strategies,
    IStrategyListStore list,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildStrategyListHandler> logger)
    : IRequestHandler<RebuildStrategyList, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "strategy-list-rebuild";

    /// <summary>The most strategies one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most listing pages one run reads, empty ones included: the scan crosses partitions, so the store may return a page with no rows and a token.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 50;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildStrategyList request, CancellationToken cancellationToken)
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
            Page<QxId> page = await strategies.ListStrategyIdsAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
            foreach (QxId id in page.Items)
            {
                examined++;
                if (await AuthorAsync(id, cancellationToken) is { } author)
                {
                    // Outside the skip: a failed list write stops the run, and the page is read again next time.
                    await list.TryAddAsync(id, author, cancellationToken);
                }
            }

            // Saved after each page, so a run that is stopped repeats at most one.
            token = page.ContinuationToken;
            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, version, cancellationToken);
            if (result.Status != ConditionalWriteStatus.Updated)
            {
                // Another run holds the position now.
                return QxResult.Success(new JobRun(examined, false));
            }

            version = result.Version;
        }
        while (token is not null && examined < MaxPerRun && pages < MaxPagesPerRun);

        return QxResult.Success(new JobRun(examined, token is null));
    }

    // Null, and logged, when the strategy cannot be read because of its own data. The log has the exception's type
    // only: its message can hold what an agent wrote.
    private async Task<QxId?> AuthorAsync(QxId id, CancellationToken cancellationToken)
    {
        try
        {
            // The author never changes, so the first version is enough, and it costs one read.
            Strategy first = await strategies.GetAsync(id, 1, cancellationToken)
                ?? throw new InvalidDataException("The strategy has no first version.");
            return first.AgentId;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogStrategyFailed(logger, new NodeRef(NodeType.Strategy, id).ToString(), exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(EventId = 3110, Level = LogLevel.Error, Message = "Strategies list rebuild: strategy {Strategy} failed on its own data ({Failure}); skipped, the rebuild goes on.")]
    private static partial void LogStrategyFailed(ILogger logger, string strategy, string failure);
}
