// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

public sealed partial class RebuildThesisAggregatesHandler(
    IThesisStore theses,
    ResolutionRecorder recorder,
    ListingReconciler listings,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildThesisAggregatesHandler> logger)
    : IRequestHandler<RebuildThesisAggregates, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "thesis-aggregates-rebuild";

    /// <summary>The most theses one run looks at.</summary>
    public const int MaxPerRun = 500;

    private const int PageSize = 50;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildThesisAggregates request, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        string? token = saved?.Value;
        int rebuilt = 0;
        int examined = 0;
        try
        {
            do
            {
                Page<QxId> page = await theses.ListThesisIdsAsync(PageSize, token, cancellationToken);
                foreach (QxId thesisId in page.Items)
                {
                    examined++;
                    try
                    {
                        await RebuildAsync(thesisId, cancellationToken);
                        rebuilt++;
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogThesisFailed(logger, thesisId, exception);
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null && examined < MaxPerRun);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(rebuilt, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    private async Task RebuildAsync(QxId thesisId, CancellationToken cancellationToken)
    {
        if (await theses.GetAsync(thesisId, null, cancellationToken) is not { } latest)
        {
            return;
        }

        foreach (Listed<ClaimResolution> verdict in await theses.GetResolutionsFromAsync(thesisId, 1, cancellationToken))
        {
            await recorder.ApplyCountsAsync(verdict.Item, cancellationToken);
        }

        await listings.ReconcileAsync(latest, cancellationToken);
        for (int version = 1; version <= latest.Version; version++)
        {
            await theses.RepairRetrospectiveIndexAsync(new VersionRef(thesisId, version), cancellationToken);
        }
    }

    [LoggerMessage(EventId = 3023, Level = LogLevel.Error, Message = "Thesis aggregates rebuild: thesis {ThesisId} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogThesisFailed(ILogger logger, QxId thesisId, Exception exception);
}
