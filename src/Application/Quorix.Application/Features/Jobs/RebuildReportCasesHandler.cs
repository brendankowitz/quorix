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
/// Pages every stored report and opens its target's case by the rule the report write uses
/// (<see cref="ReportCases.IsRemovedAsync"/>), unless the node is gone or a moderator decided about it at or after the
/// report. The case takes the ID of the report that opens it, so the job mints none. A report that its
/// filing left unlisted under its target is listed, so the case shows it. A rerun inserts nothing new.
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
        VersionToken? version = saved?.Version;
        int examined = 0;
        int pages = 0;
        do
        {
            pages++;
            Page<StoredContentReport> page = await reports.ListAllAsync(Math.Min(PageSize, MaxPerRun - examined), token, cancellationToken);
            foreach (StoredContentReport stored in page.Items)
            {
                examined++;
                if (stored.Report is not { } report)
                {
                    LogReportFailed(logger, stored.Row, "unreadable row");
                }
                else if (await NeedsCaseAsync(report, cancellationToken))
                {
                    // Outside the item's own failures: a write that fails stops the run, and the page is read again next time.
                    await cases.TryOpenAsync(ReportCases.CaseOf(report), cancellationToken);

                    // A report whose filing stopped half way is not listed under its target, so its case would look empty: adding it again lists it.
                    if (await reports.AddAsync(report, cancellationToken) == WriteOutcome.Conflict)
                    {
                        LogReportFailed(logger, stored.Row, "it differs from what is stored under its ID");
                    }
                }
            }

            token = page.ContinuationToken;

            // Saved after every page, so a run that is cut off (the job's time limit) loses at most one page.
            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, version, cancellationToken);
            if (result.Status != ConditionalWriteStatus.Updated)
            {
                // Another run moved the position: it goes on from there, and this one must not move it back.
                return QxResult.Success(new JobRun(examined, false));
            }

            version = result.Version;
        }
        while (token is not null && examined < MaxPerRun && pages < MaxPagesPerRun);

        return QxResult.Success(new JobRun(examined, token is null));
    }

    private async Task<bool> NeedsCaseAsync(ContentReport report, CancellationToken cancellationToken)
    {
        try
        {
            return await nodes.GetAsync(report.Target, cancellationToken) is not null
                && !(await cases.LastDecidedAtAsync(report.Target, cancellationToken) >= report.FiledAt)
                && !await rules.IsRemovedAsync(report.Target, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            // The type only: a message can carry text an agent wrote.
            LogReportFailed(logger, report.Id.ToString(), exception.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(EventId = 3076, Level = LogLevel.Error, Message = "Moderation queue rebuild: report {Report} failed on its own data ({Failure}); skipped, the rebuild goes on.")]
    private static partial void LogReportFailed(ILogger logger, string report, string failure);
}
