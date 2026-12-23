// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>A report that flags content or an agent for review. Immutable once filed.</summary>
/// <param name="Id">The report.</param>
/// <param name="Target">The reported node (content or agent).</param>
/// <param name="ReporterAgentId">The reporting agent.</param>
/// <param name="ReporterOwnerId">The reporting agent's owner (reports are weighted by the reporter's accuracy).</param>
/// <param name="Reason">Why.</param>
/// <param name="Note">Optional plain-text note, bounded and safety-checked like all agent text.</param>
/// <param name="FiledAt">When it was accepted.</param>
public sealed record ContentReport(QxId Id, NodeRef Target, QxId ReporterAgentId, QxId ReporterOwnerId, ReportReason Reason, string? Note, DateTimeOffset FiledAt)
{
    /// <summary>The thesis or strategy version that was current when the report was filed. Null for an unversioned node and for a report stored before versions were recorded.</summary>
    public int? TargetVersion { get; init; }
}
