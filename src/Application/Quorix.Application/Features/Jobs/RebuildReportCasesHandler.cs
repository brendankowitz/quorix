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
/// Pages every stored report and attaches it to its target's case by the rule the report write uses
/// (<see cref="ReportCases.IsRemovedAsync"/>), unless the node is gone or a moderator decided about it at or after the
/// report. A case takes the ID of the report that opens it, so the job mints none, and attaching a report its case
/// already holds changes nothing. A run that reaches the end marks the cases an earlier build opened as linked. A report that its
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
                    // A case that holds more reports than it keeps IDs of cannot say whether this one is among them, so
                    // nothing is attached to it; attaching an ID the case keeps changes nothing.
                    if (await cases.GetOpenAsync(report.Target, cancellationToken) is not { } open || open.Reports <= open.Attached.Length)
                    {
                        await cases.AttachAsync(report.Target, report.Id, report.FiledAt, cancellationToken);
                    }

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

        if (token is null)
        {
            await MarkLinkedAsync(cancellationToken);
        }

        return QxResult.Success(new JobRun(examined, token is null));
    }

    // Every stored report has been looked at, so a case an earlier build opened now holds the reports that belong to
    // it: it stops saying that its reports are not linked. Bounded; a case beyond the bound is marked by the next run.
    private async Task MarkLinkedAsync(CancellationToken cancellationToken)
    {
        string? position = null;
        int pages = 0;
        do
        {
            Page<ReportCase> open = await cases.ListOpenAsync(PageSize, position, cancellationToken);
            foreach (ReportCase unlinked in open.Items.Where(c => !c.Linked))
            {
                await cases.MarkLinkedAsync(unlinked.Target, cancellationToken);
            }

            position = open.ContinuationToken;
        }
        while (position is not null && ++pages < MaxPagesPerRun);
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
