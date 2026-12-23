// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>The rules of the moderation queue that the report write and the rebuild job share.</summary>
public sealed class ReportCases(IReportCaseStore cases, EnforcementHistoryReader histories, TimeProvider timeProvider)
{
    /// <summary>
    /// Opens the case of <paramref name="report"/>'s target unless one is open. A node a moderator already removed
    /// gets no case: nothing more can be done to it, so the case could only be dismissed.
    /// </summary>
    public async Task OpenAsync(ContentReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!await IsRemovedAsync(report.Target, cancellationToken))
        {
            await cases.TryOpenAsync(CaseOf(report), cancellationToken);
        }
    }

    /// <summary>The case <paramref name="report"/> opens: it takes the report's ID and time, so none is minted.</summary>
    public static ReportCase CaseOf(ContentReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new ReportCase(report.Id, report.Target, report.FiledAt);
    }

    /// <summary>True while a moderator's removal of <paramref name="node"/> stands.</summary>
    public async Task<bool> IsRemovedAsync(NodeRef node, CancellationToken cancellationToken) =>
        ContentRemovals.InForce(await histories.ReadAllAsync(node, cancellationToken), timeProvider.GetUtcNow());
}
