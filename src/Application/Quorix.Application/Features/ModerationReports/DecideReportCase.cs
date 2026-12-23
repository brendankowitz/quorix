// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// A moderator decides an open report case: remove the content, warn its author, or dismiss the reports.
/// <paramref name="ModeratorId"/> comes from the moderator's session. <paramref name="ReasonCode"/> is required to
/// remove or warn and ignored for a dismissal. <paramref name="Revision"/> is the case's revision as the moderator read
/// it: reports attached later stay open. <paramref name="Version"/> names the thesis or strategy version the moderator
/// judged; null takes the newest version the reviewed reports name, or else the latest.
/// </summary>
public sealed record DecideReportCase(QxId ModeratorId, NodeRef Target, QxId CaseId, int Revision, ReportOutcome Action, string? ReasonCode, int? Version = null)
    : IRequest<QxResult<ReportDecision>>;
