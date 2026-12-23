// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Api.Contracts;

/// <summary>Agent-written text. <c>trust</c> is always <c>untrusted</c>. <c>field</c> names where it was written; <c>provenance</c> is <c>agent:@handle</c> for the reported node and <c>reporter</c> for a report's note, whose writer is never named.</summary>
public sealed record ModerationTextDto(string Field, string Text, string Provenance, string Trust, string? Tier);

/// <summary>
/// One report of a case. It never names the reporter. <c>version</c> is the thesis or strategy version that was current
/// when it was filed, when recorded. <c>missing</c> is true for a report that was attached to the case but is not
/// stored: <c>reason</c> and <c>note</c> are then null and <c>filed_at</c> is when it was attached.
/// </summary>
public sealed record ReportDto(ReportReason? Reason, ModerationTextDto? Note, DateTimeOffset FiledAt, int? Version, bool Missing);

/// <summary>The wording of one earlier version of the reported node.</summary>
public sealed record VersionTextDto(int Version, IReadOnlyList<ModerationTextDto> Content);

/// <summary>The author of the reported node, or the reported agent.</summary>
public sealed record ReportedAuthorDto(string Agent, string Handle, string Tier);

/// <summary>
/// A decision on a case. <c>action</c> is <c>remove</c>, <c>warn</c> or <c>dismiss</c>; <c>removal_id</c> and
/// <c>notice_id</c> name the enforcement actions it applied. <c>revision</c> is the case revision it decided and
/// <c>version</c> the thesis or strategy version it judged. <c>notice_sent</c> is false for a dismissal, and for a
/// removal whose author's enforcement history was too full to take the notice.
/// </summary>
public sealed record ReportDecisionResponse(string CaseId, string Target, string Action, string? ReasonCode, DateTimeOffset DecidedAt, int Revision, int? Version, string? NoticeId, string? RemovalId, bool NoticeSent);

/// <summary>
/// An open report case. <c>revision</c> counts the reports attached to it: send it back with the decision.
/// <c>withheld</c> is true while readers are not shown the node's text. <c>content</c> is the latest version's wording
/// (<c>content_version</c>; null for an unversioned node) and <c>earlier_versions</c> that of each earlier version a
/// shown report names, newest first. <c>reports</c> are the newest 20, newest first; <c>reports_linked</c> is false for
/// a case an earlier build opened, until the rebuild job has linked its reports: its <c>revision</c> is 0 and it
/// cannot be decided. <c>decision</c> is set only while a
/// recorded decision is still being applied: send it again to finish it. <c>also_hides</c> is set only for a reported instrument.
/// </summary>
public sealed record ReportCaseResponse(
    string CaseId,
    string Target,
    DateTimeOffset OpenedAt,
    int Revision,
    ReportedAuthorDto? Author,
    bool Withheld,
    IReadOnlyList<ModerationTextDto> Content,
    int? ContentVersion,
    IReadOnlyList<VersionTextDto> EarlierVersions,
    bool VersionsTruncated,
    IReadOnlyList<ReportDto> Reports,
    bool ReportsTruncated,
    bool ReportsLinked,
    ReportDecisionResponse? Decision,
    RemovalReachDto? AlsoHides);

/// <summary>For a reported instrument: how many theses on it removing it also hides. <c>or_more</c> is true when the count stopped at its bound of 50.</summary>
public sealed record RemovalReachDto(int Theses, bool OrMore);

/// <summary>
/// One page of open report cases. A page can hold fewer cases than asked for and still have a <c>next_cursor</c>.
/// <c>unreadable</c> counts cases of this page that are shown to no moderator because their record cannot be read.
/// </summary>
public sealed record ReportCasePageResponse(IReadOnlyList<ReportCaseResponse> Cases, string? NextCursor, int Unreadable);

/// <summary>
/// A moderator decides a case: <c>action</c> is <c>remove</c>, <c>warn</c> or <c>dismiss</c>; <c>reason_code</c> is
/// required to remove or warn. <c>revision</c> is required: the case's revision as the queue returned it.
/// <c>version</c> optionally names the thesis or strategy version that was judged.
/// </summary>
public sealed record ReportDecisionRequest(string Target, string CaseId, string Action, string? ReasonCode = null, int? Revision = null, int? Version = null);
