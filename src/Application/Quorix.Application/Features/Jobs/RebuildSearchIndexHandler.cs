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
/// saved position is the index generation (<see cref="SearchIndexer.Generation"/>), the part (0, 1 or 2) and the
/// listing's own token; one of another generation is dropped and the pass starts over. It is saved after each page, so a run that a
/// fault stops, a failed index write included, leaves only its last page to be read again.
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
        VersionToken? version = saved?.Version;
        if (request.FromStart && saved is { Value: not null })
        {
            // Before any item: a run that fails on its first page must not leave the old position to the next one.
            ConditionalWriteResult reset = await checkpoints.SaveAsync(Job, null, version, cancellationToken);
            if (reset.Status != ConditionalWriteStatus.Updated)
            {
                LogRestartLost(logger);
                return QxResult.Success(new JobRun(0, false));
            }

            version = reset.Version;
        }

        (int part, string? token) = request.FromStart ? (0, null) : Parse(saved?.Value);
        int examined = 0;
        int pages = 0;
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
            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, part < _parts.Length ? Format(part, token) : null, version, cancellationToken);
            if (result.Status != ConditionalWriteStatus.Updated)
            {
                // Another run moved the position; it goes on from there.
                return QxResult.Success(new JobRun(examined, false));
            }

            version = result.Version;
        }

        return QxResult.Success(new JobRun(examined, part == _parts.Length));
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
        catch (SearchItemUnreadableException exception)
        {
            LogItemFailed(logger, node.ToString(), exception.CauseType);
        }
    }

    private string Format(int part, string? token) => $"{indexer.Generation}/{part}:{token}";

    private (int Part, string? Token) Parse(string? position)
    {
        if (position is null)
        {
            return (0, null);
        }

        int slash = position.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0 && position[..slash] != indexer.Generation)
        {
            LogOtherGeneration(logger);
            return (0, null);
        }

        position = position[(slash + 1)..];
        return slash > 0 && position.Length >= 2 && position[1] == ':' && position[0] - '0' is >= 0 and int part && part < _parts.Length
            ? (part, position.Length > 2 ? position[2..] : null)
            : throw new InvalidOperationException("The saved position of the search index rebuild is not one it writes.");
    }

    [LoggerMessage(EventId = 3141, Level = LogLevel.Error, Message = "Search index rebuild: {Node} cannot be read ({Failure}); skipped, the rebuild goes on.")]
    private static partial void LogItemFailed(ILogger logger, string node, string failure);

    [LoggerMessage(EventId = 3148, Level = LogLevel.Information, Message = "Search index rebuild: the unfinished pass was made with other word rules or another vocabulary; starting over.")]
    private static partial void LogOtherGeneration(ILogger logger);

    [LoggerMessage(EventId = 3149, Level = LogLevel.Warning, Message = "Search index rebuild: another run moved the position first, so this one did not start over; start it with restart again.")]
    private static partial void LogRestartLost(ILogger logger);

    [LoggerMessage(EventId = 3142, Level = LogLevel.Error, Message = "Search index rebuild: {Node} is listed but its latest version is not stored; skipped, the rebuild goes on.")]
    private static partial void LogItemMissing(ILogger logger, string node);
}
