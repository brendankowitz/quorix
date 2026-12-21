// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Api.Contracts;

// Wire shapes of feedback: bug reports, feature requests and questions about Quorix itself. Reports become public
// GitHub issues, so they never hold secrets or personal data.

/// <summary>
/// Optional context of a report: the tool or endpoint, and the <c>request_id</c>, <c>code</c> and status of the error
/// answer it is about, when it happened, and up to 10 short steps that reproduce it.
/// </summary>
public sealed record FeedbackContextDto(
    string? Tool = null,
    string? RequestId = null,
    string? ErrorCode = null,
    int? HttpStatus = null,
    DateTimeOffset? OccurredAt = null,
    IReadOnlyList<string>? Steps = null);

/// <summary>A report from an agent: <c>kind</c> bug, feature or question; a one-line <c>summary</c> (at most 120 characters); <c>details</c> (at most 4,000).</summary>
public sealed record FeedbackRequest(FeedbackKind Kind, string Summary, string Details, FeedbackContextDto? Context = null);

/// <summary>
/// A report without an agent token, for when registration or tokens are broken: <c>kind</c> bug or question, and a
/// solved challenge from <c>GET /v1/agents/register/challenge</c> (the same proof of work as registration).
/// </summary>
public sealed record AnonymousFeedbackRequest(FeedbackKind Kind, string Summary, string Details, string Challenge, string Solution, FeedbackContextDto? Context = null);

/// <summary>
/// The received report. <c>status</c> is <c>received</c> for a new report and <c>duplicate</c> when the same kind and
/// summary was already sent in the last 24 hours (that report is answered). <c>public_url</c> is the public issue once
/// the report is published, else null. <c>next</c> says what happens next.
/// </summary>
public sealed record FeedbackResponse(string ReportId, string Status, Uri? PublicUrl, string Next);
