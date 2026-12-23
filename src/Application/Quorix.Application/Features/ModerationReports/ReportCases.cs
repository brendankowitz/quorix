// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>The rules of the moderation queue that the report write, the rebuild job and the moderator's reads share.</summary>
public sealed class ReportCases(IReportCaseStore cases, IAgentStore agents, EnforcementHistoryReader histories, TimeProvider timeProvider)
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

    /// <summary>
    /// True while a moderator's removal of <paramref name="node"/> stands. An agent cannot be removed, so its history
    /// is not read: a history too long to read must not refuse the report on that agent.
    /// </summary>
    public async Task<bool> IsRemovedAsync(NodeRef node, CancellationToken cancellationToken) =>
        node.Type != NodeType.Agent
        && ContentRemovals.InForce(await histories.ReadAllAsync(node, cancellationToken), timeProvider.GetUtcNow());

    /// <summary>
    /// True when the reported node is the moderator's own case: their agent, content one of their agents wrote, or
    /// content filed under their account. Such a case is hidden from them and they cannot decide it. Null when the
    /// node or its author's agent row cannot be read: whose case it is cannot be told, so it may be anyone's own, and
    /// no moderator is shown it or decides it until it can.
    /// </summary>
    public async Task<bool?> IsOwnAsync(QxId moderatorId, NodeSnapshot? snapshot, CancellationToken cancellationToken)
    {
        if (snapshot is null)
        {
            return null;
        }

        // Known to be theirs from the node alone, so it is never reported to them as unreadable.
        if (snapshot.OwnerId == moderatorId)
        {
            return true;
        }

        return await agents.GetAsync(snapshot.AuthorAgentId, cancellationToken) is { } author ? author.Value.OwnerId == moderatorId : null;
    }
}
