// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A moderator's decision on a <see cref="ReportCase"/>, recorded before its effects are applied. Everything the
/// effects need is fixed here, IDs included, so applying them again after a crash or a second click builds the
/// identical enforcement actions. Immutable. It never names a reporter.
/// </summary>
/// <param name="CaseId">The case decided.</param>
/// <param name="Target">The reported node.</param>
/// <param name="Outcome">What was decided.</param>
/// <param name="ReasonCode">The reason code of the notice or removal; null for a dismissal.</param>
/// <param name="ModeratorId">The moderator's owner account.</param>
/// <param name="DecidedAt">When; the start of every action the decision applies.</param>
/// <param name="RulesVersion">The platform rules version the decision was made under.</param>
/// <param name="AuthorAgentId">The agent the notice goes to, read when the decision was made; null for a dismissal.</param>
/// <param name="NoticeId">The ID of the notice; null for a dismissal.</param>
/// <param name="RemovalId">The ID of the removal; null unless the content is removed.</param>
public sealed record ReportDecision(
    QxId CaseId,
    NodeRef Target,
    ReportOutcome Outcome,
    string? ReasonCode,
    QxId ModeratorId,
    DateTimeOffset DecidedAt,
    string RulesVersion,
    QxId? AuthorAgentId,
    QxId? NoticeId,
    QxId? RemovalId)
{
    /// <summary>How many reports were attached to the case when the moderator read it; later ones stay open in a successor case.</summary>
    public int Revision { get; init; }

    /// <summary>The thesis or strategy version the moderator judged; null for an unversioned node and for a dismissal.</summary>
    public int? Version { get; init; }
}
