// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Pages every stored report and attaches it to its target's case by the rule the report write uses
/// (<see cref="ReportCases.IsRemovedAsync"/>), unless the node is gone or a moderator decided about it at or after the
/// report. A case takes the ID of the report that opens it, so the job mints none, and attaching a report its case
/// already holds changes nothing. A case this job or an earlier build opened is not linked, so nobody can decide it,
/// until a run reaches the end and links it to all reports of its target in one write (<see cref="ReportCase.Link"/>).
/// A report that its filing left unlisted under its target is listed, so the case holds it. A rerun inserts nothing new.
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

    /// <summary>The most report pages read to link one case; beyond them it stays not linked, and that is logged.</summary>
    public const int MaxReportPages = 100;

    private const int PageSize = 50;

    private const int MaxLinkAttempts = 8;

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
                    await AttachAsync(report, cancellationToken);

                    // A report whose filing stopped half way is not listed under its target, so linking would miss it: adding it again lists it.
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
            await LinkAllAsync(cancellationToken);
        }

        return QxResult.Success(new JobRun(examined, token is null));
    }

    private async Task AttachAsync(ContentReport report, CancellationToken cancellationToken)
    {
        if (await cases.GetOpenAsync(report.Target, cancellationToken) is not { } open)
        {
            // Not linked: this report is one of an unknown number, and the end of the pass links them all. When a
            // report filed meanwhile opened the case first, that case is linked and this one is attached to it.
            ReportCase opened = ReportCase.Open(report.Target, report.Id, report.FiledAt) with { Linked = false };
            if (!await cases.TryReplaceOpenAsync(null, opened, cancellationToken))
            {
                await cases.AttachAsync(report.Target, report.Id, report.FiledAt, cancellationToken);
            }
        }
        else if (open.Linked && open.Reports <= open.Attached.Length)
        {
            // Changes nothing when the case holds it. A linked case that holds more reports than it keeps IDs of cannot
            // say whether this one is among them; it was attached when it was filed, so nothing is attached again.
            await cases.AttachAsync(report.Target, report.Id, report.FiledAt, cancellationToken);
        }
    }

    // Every stored report has been looked at and is listed under its target, so a case that is not linked can now be
    // linked to all of them. Bounded; a case beyond the bound is linked by the next run that reaches the end.
    private async Task LinkAllAsync(CancellationToken cancellationToken)
    {
        string? position = null;
        int pages = 0;
        do
        {
            Page<ReportCase> open = await cases.ListOpenAsync(PageSize, position, cancellationToken);
            foreach (ReportCase unlinked in open.Items.Where(c => !c.Linked))
            {
                await LinkAsync(unlinked.Target, cancellationToken);
            }

            position = open.ContinuationToken;
        }
        while (position is not null && ++pages < MaxPagesPerRun);
    }

    private async Task LinkAsync(NodeRef target, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxLinkAttempts; attempt++)
        {
            // Read before the reports: a report attached after this read changes the case, and the write is refused.
            if (await cases.GetOpenAsync(target, cancellationToken) is not { Linked: false } open)
            {
                return;
            }

            IReadOnlyList<AttachedReport>? stored;
            try
            {
                stored = await UndecidedAsync(target, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                LogCaseNotLinked(logger, open.Id.ToString(), exception.GetType().Name);
                return;
            }

            if (stored is null)
            {
                LogCaseNotLinked(logger, open.Id.ToString(), "too many reports");
                return;
            }

            if (await cases.TryReplaceOpenAsync(open, open.Link(stored), cancellationToken))
            {
                return;
            }
        }

        throw new InvalidOperationException($"The open report case of {target} kept changing; the next run links it.");
    }

    // The reports of a target that no decision covers, or null when there are more than one run reads.
    private async Task<IReadOnlyList<AttachedReport>?> UndecidedAsync(NodeRef target, CancellationToken cancellationToken)
    {
        DateTimeOffset? decidedAt = await cases.LastDecidedAtAsync(target, cancellationToken);
        List<AttachedReport> found = [];
        string? position = null;
        int pages = 0;
        do
        {
            Page<ContentReport> page = await reports.ListAsync(target, PageSize, position, cancellationToken);
            found.AddRange(page.Items.Where(r => !(decidedAt >= r.FiledAt)).Select(r => new AttachedReport(r.Id, r.FiledAt)));
            position = page.ContinuationToken;
        }
        while (position is not null && ++pages < MaxReportPages);

        return position is null ? found : null;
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

    [LoggerMessage(EventId = 3078, Level = LogLevel.Error, Message = "Moderation queue rebuild: case {Case} could not be linked to its reports ({Failure}); nobody can decide it until a later run links it.")]
    private static partial void LogCaseNotLinked(ILogger logger, string @case, string failure);
}
