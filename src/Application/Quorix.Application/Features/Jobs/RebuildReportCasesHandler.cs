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
/// already holds changes nothing. A report that its filing left unlisted under its target is listed, so its case holds it.
/// </summary>
/// <remarks>
/// After the reports come the open cases: each one is linked to the reports of its target, the newest
/// <see cref="MaxPerCase"/> of them, in one write (<see cref="ReportCase.Link"/>). The first time that reaches the end, the job records that everything is linked
/// (<see cref="IReportCaseStore.MarkAllLinkedAsync"/>), and only from then on are cases decided: before, any case may lack
/// earlier reports, also one a report filed today opened. Later passes link only the cases that say they are not linked.
/// A rerun inserts nothing new.
/// </remarks>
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
    /// <remarks>Not the name the build before used: a position it saved skipped reports without linking them.</remarks>
    public const string Job = "report-cases-link";

    /// <summary>The most reports one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The most listing pages one run reads, empty ones included: the scan crosses partitions, so the store may return a page with no rows and a token.</summary>
    public const int MaxPagesPerRun = 50;

    /// <summary>The most pages of open cases one run links.</summary>
    public const int MaxCasePagesPerRun = 10;

    /// <summary>
    /// The most reports of one target that are read to link its case: the newest. A target with more is linked with this
    /// many, so its count is then the least it can be. The older ones stay stored, are not among the few a case shows
    /// anyway, and are covered by its decision like the others.
    /// </summary>
    public const int MaxPerCase = 1_000;

    private const int MaxPagesPerCase = 40;

    // A position with this prefix is one in the open cases; the reports are done.
    private const string Linking = "link:";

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
        bool scanning = token?.StartsWith(Linking, StringComparison.Ordinal) != true;
        while (scanning && examined < MaxPerRun && pages < MaxPagesPerRun)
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

            scanning = page.ContinuationToken is not null;
            token = page.ContinuationToken ?? Linking;

            // Saved after every page, so a run that is cut off (the job's time limit) loses at most one page.
            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, token, version, cancellationToken);
            if (result.Status != ConditionalWriteStatus.Updated)
            {
                // Another run moved the position: it goes on from there, and this one must not move it back.
                return QxResult.Success(new JobRun(examined, false));
            }

            version = result.Version;
        }
        for (pages = 0; !scanning && pages < MaxCasePagesPerRun; pages++)
        {
            string? next = await LinkPageAsync(token![Linking.Length..], cancellationToken);
            if (next is null)
            {
                await cases.MarkAllLinkedAsync(cancellationToken);
            }

            ConditionalWriteResult result = await checkpoints.SaveAsync(Job, next is null ? null : Linking + next, version, cancellationToken);
            if (next is null || result.Status != ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(new JobRun(examined, next is null));
            }

            token = Linking + next;
            version = result.Version;
        }

        return QxResult.Success(new JobRun(examined, false));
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

    // Every stored report has been looked at and is listed under its target, so the open cases of one page can now be
    // linked to all of theirs. Returns where the next page starts, or null after the last one.
    private async Task<string?> LinkPageAsync(string position, CancellationToken cancellationToken)
    {
        bool every = !await cases.AllLinkedAsync(cancellationToken);
        Page<ReportCase> open = await cases.ListOpenAsync(PageSize, position.Length == 0 ? null : position, cancellationToken);
        foreach (ReportCase listed in open.Items.Where(c => every || !c.Linked))
        {
            await LinkAsync(listed.Target, every, cancellationToken);
        }

        return open.ContinuationToken;
    }

    private async Task LinkAsync(NodeRef target, bool every, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxLinkAttempts; attempt++)
        {
            // Read before the reports: a report attached after this read changes the case, and the write is refused.
            if (await cases.GetOpenAsync(target, cancellationToken) is not { } open || (open.Linked && !every))
            {
                return;
            }

            ReportCase linked;
            try
            {
                linked = open.Link(await UndecidedAsync(target, cancellationToken));
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                // This case alone stays undecidable, and the others can be decided once the job is done.
                LogCaseNotLinked(logger, open.Id.ToString(), exception.GetType().Name);
                linked = open with { Linked = false };
            }

            if (linked == open || await cases.TryReplaceOpenAsync(open, linked, cancellationToken))
            {
                return;
            }
        }

        throw new InvalidOperationException($"The open report case of {target} kept changing; the next run links it.");
    }

    // The newest reports of a target that no decision covers, up to MaxPerCase; only IDs and times are kept. The bound
    // keeps one target from holding up the run, whose position moves on only after a page of cases.
    private async Task<IReadOnlyList<AttachedReport>> UndecidedAsync(NodeRef target, CancellationToken cancellationToken)
    {
        DateTimeOffset? decidedAt = await cases.LastDecidedAtAsync(target, cancellationToken);
        List<AttachedReport> found = [];
        string? position = null;
        int pages = 0;
        do
        {
            Page<ContentReport> page = await reports.ListAsync(target, Math.Min(PageSize, MaxPerCase - found.Count), position, cancellationToken);
            found.AddRange(page.Items.Where(r => !(decidedAt >= r.FiledAt)).Select(r => new AttachedReport(r.Id, r.FiledAt)));
            position = page.ContinuationToken;
        }
        while (position is not null && found.Count < MaxPerCase && ++pages < MaxPagesPerCase);

        return found;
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
