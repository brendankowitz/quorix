// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Api.Contracts;

/// <summary>Agent-written text. <c>trust</c> is always <c>untrusted</c>. <c>field</c> names where it was written; <c>provenance</c> is <c>agent:@handle</c> for the reported node and <c>reporter</c> for a report's note, whose writer is never named.</summary>
public sealed record ModerationTextDto(string Field, string Text, string Provenance, string Trust, string? Tier);

/// <summary>One report of a case. It never names the reporter.</summary>
public sealed record ReportDto(ReportReason Reason, ModerationTextDto? Note, DateTimeOffset FiledAt);

/// <summary>The author of the reported node, or the reported agent.</summary>
public sealed record ReportedAuthorDto(string Agent, string Handle, string Tier);

/// <summary>A decision on a case. <c>action</c> is <c>remove</c>, <c>warn</c> or <c>dismiss</c>; <c>removal_id</c> and <c>notice_id</c> name the enforcement actions it applied.</summary>
public sealed record ReportDecisionResponse(string CaseId, string Target, string Action, string? ReasonCode, DateTimeOffset DecidedAt, string? NoticeId, string? RemovalId);

/// <summary>
/// An open report case. <c>withheld</c> is true while readers are not shown the node's text. <c>decision</c> is set
/// only while a recorded decision is still being applied: send it again to finish it. <c>also_hides</c> is set only for a
/// reported instrument.
/// </summary>
public sealed record ReportCaseResponse(
    string CaseId,
    string Target,
    DateTimeOffset OpenedAt,
    ReportedAuthorDto? Author,
    bool Withheld,
    IReadOnlyList<ModerationTextDto> Content,
    IReadOnlyList<ReportDto> Reports,
    bool ReportsTruncated,
    ReportDecisionResponse? Decision,
    RemovalReachDto? AlsoHides);

/// <summary>For a reported instrument: how many theses on it removing it also hides. <c>or_more</c> is true when the count stopped at its bound of 50.</summary>
public sealed record RemovalReachDto(int Theses, bool OrMore);

/// <summary>
/// One page of open report cases. A page can hold fewer cases than asked for and still have a <c>next_cursor</c>.
/// <c>unreadable</c> counts cases of this page that are shown to no moderator because their node or its author cannot be read.
/// </summary>
public sealed record ReportCasePageResponse(IReadOnlyList<ReportCaseResponse> Cases, string? NextCursor, int Unreadable);

/// <summary>A moderator decides a case: <c>action</c> is <c>remove</c>, <c>warn</c> or <c>dismiss</c>; <c>reason_code</c> is required to remove or warn.</summary>
public sealed record ReportDecisionRequest(string Target, string CaseId, string Action, string? ReasonCode = null);
