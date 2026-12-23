// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Application.Search;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages every thesis, then every strategy, then every learning, and indexes each (<see cref="SearchIndexer"/>). The
/// saved position is the part (0, 1 or 2) and the listing's own token.
/// </summary>
public sealed partial class RebuildSearchIndexHandler(
    IThesisStore theses,
    IStrategyStore strategies,
    ILearningStore learnings,
    SearchIndexer indexer,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildSearchIndexHandler> logger)
    : IRequestHandler<RebuildSearchIndex, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "search-index-rebuild";

    /// <summary>The most items one run indexes.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most listing pages one run reads, empty ones included: a scan may return a page with no items and a token.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 50;

    private readonly (NodeType Type, Func<int, string?, CancellationToken, Task<Page<QxId>>> ListAsync)[] _parts =
    [
        (NodeType.Thesis, theses.ListThesisIdsAsync),
        (NodeType.Strategy, strategies.ListStrategyIdsAsync),
        (NodeType.Learning, learnings.ListLearningIdsAsync),
    ];

    public async Task<QxResult<JobRun>> HandleAsync(RebuildSearchIndex request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        (int part, string? token) = Parse(saved?.Value);
        int examined = 0;
        int pages = 0;
        try
        {
            while (part < _parts.Length && examined < MaxPerRun && pages < MaxPagesPerRun)
            {
                pages++;
                Page<QxId> page = await _parts[part].ListAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
                foreach (QxId id in page.Items)
                {
                    examined++;
                    await IndexAsync(new NodeRef(_parts[part].Type, id), cancellationToken);
                }

                token = page.ContinuationToken;
                part += token is null ? 1 : 0;
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, Format(part, token), saved?.Version, cancellationToken);
            throw;
        }

        string? position = part < _parts.Length ? Format(part, token) : null;
        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, position, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(examined, position is null && result.Status == ConditionalWriteStatus.Updated));
    }

    private async Task IndexAsync(NodeRef node, CancellationToken cancellationToken)
    {
        try
        {
            if (!await indexer.IndexAsync(node, cancellationToken))
            {
                LogItemMissing(logger, node.ToString());
            }
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogItemFailed(logger, node.ToString(), exception);
        }
    }

    private static string Format(int part, string? token) => $"{part}:{token}";

    private (int Part, string? Token) Parse(string? position)
    {
        if (position is null)
        {
            return (0, null);
        }

        return position.Length >= 2 && position[1] == ':' && position[0] - '0' is >= 0 and int part && part < _parts.Length
            ? (part, position.Length > 2 ? position[2..] : null)
            : throw new InvalidOperationException("The saved position of the search index rebuild is not one it writes.");
    }

    [LoggerMessage(EventId = 3141, Level = LogLevel.Error, Message = "Search index rebuild: {Node} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogItemFailed(ILogger logger, string node, Exception exception);

    [LoggerMessage(EventId = 3142, Level = LogLevel.Error, Message = "Search index rebuild: {Node} is listed but its latest version is not stored; skipped, the rebuild goes on.")]
    private static partial void LogItemMissing(ILogger logger, string node);
}
