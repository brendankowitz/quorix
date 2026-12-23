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
    /// Attaches <paramref name="report"/> to its target's open case, opening one when there is none. A node a
    /// moderator already removed gets no case: nothing more can be done to it, so the case could only be dismissed.
    /// Called before the report is stored, so a stored report always belongs to a case.
    /// </summary>
    public async Task AttachAsync(ContentReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!await IsRemovedAsync(report.Target, cancellationToken))
        {
            await cases.AttachAsync(report.Target, report.Id, report.FiledAt, cancellationToken);
        }
    }

    /// <summary>
    /// True while a moderator's removal of <paramref name="node"/> stands. An agent cannot be removed, so its history
    /// is not read: a history too long to read must not refuse the report on that agent.
    /// </summary>
    public async Task<bool> IsRemovedAsync(NodeRef node, CancellationToken cancellationToken) =>
        node.Type != NodeType.Agent
        && ContentRemovals.InForce(await histories.ReadAllAsync(node, cancellationToken), timeProvider.GetUtcNow());
}
