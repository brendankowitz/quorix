// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Report;

/// <summary>
/// Checks the target exists, attaches the report to the target's moderation case and appends the report. The case
/// comes first: a crash between the two leaves an attached ID with no report, which the moderator is shown as a
/// report that was not stored, never a report without a case.
/// </summary>
public sealed class ReportHandler(
    StandingReader standing,
    NodeReader nodes,
    IReportStore reports,
    ReportCases cases,
    IQxIdGenerator ids,
    TimeProvider timeProvider) : IRequestHandler<Report, QxResult<ReportFiled>>
{
    public async Task<QxResult<ReportFiled>> HandleAsync(Report request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        if (await nodes.GetVisibleAsync(request.Target, cancellationToken) is not { } target)
        {
            return QxResult.Failure<ReportFiled>(QxError.NotFound("No visible node has that target ID; check the ID."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        ContentReport report = new(ids.NewId(), request.Target, request.AgentId, ownerId, request.Reason, request.Note, now)
        {
            // The version the reporter could read: a later revision must not replace the text a moderator reviews.
            TargetVersion = ReportCaseReader.VersionOf(target.Node),
        };
        await cases.AttachAsync(report, cancellationToken);
        if (await reports.AddAsync(report, cancellationToken) == WriteOutcome.Conflict)
        {
            // The ID is fresh, so another report under it means the generator or storage is broken.
            return QxResult.Failure<ReportFiled>(QxError.DataIntegrity($"Report {report.Id} is already recorded with different content; operators must investigate."));
        }

        return QxResult.Success(new ReportFiled(report.Id, report.Target, now));
    }
}
