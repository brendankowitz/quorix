// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages every stored report and opens its target's case through the rule the report write uses
/// (<see cref="ReportCases.OpenAsync"/>), unless the node is gone or a moderator decided about it at or after the
/// report. The case takes the ID of the report that opens it, so the job mints none. A rerun inserts nothing new.
/// </summary>
public sealed partial class RebuildReportCasesHandler(
    IReportStore reports,
    IReportCaseStore cases,
    ReportCases rules,
    NodeReader nodes,
    IJobCheckpointStore checkpoints,
    ILogger<RebuildReportCasesHandler> logger)
    : IRequestHandler<RebuildReportCases, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "report-cases-rebuild";

    /// <summary>The most reports one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most listing pages one run reads, empty ones included: the scan crosses partitions, so the store may return a page with no rows and a token.</summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 50;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildReportCases request, CancellationToken cancellationToken)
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
                Page<ContentReport> page = await reports.ListAllAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
                foreach (ContentReport report in page.Items)
                {
                    examined++;
                    try
                    {
                        if (await nodes.GetAsync(report.Target, cancellationToken) is not null
                            && !(await cases.LastDecidedAtAsync(report.Target, cancellationToken) >= report.FiledAt))
                        {
                            await rules.OpenAsync(report, cancellationToken);
                        }
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogReportFailed(logger, report.Id.ToString(), exception);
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

    [LoggerMessage(EventId = 3076, Level = LogLevel.Error, Message = "Moderation queue rebuild: report {Report} failed on its own data; skipped, the rebuild goes on.")]
    private static partial void LogReportFailed(ILogger logger, string report, Exception exception);
}
