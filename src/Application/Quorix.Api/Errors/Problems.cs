// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Quorix.Application.Results;

namespace Quorix.Api.Errors;

/// <summary>
/// RFC 9457 problem details for every refusal. <c>type</c> is <c>urn:quorix:problem:{code}</c> and the
/// <c>code</c> extension repeats the code for clients that switch on it. Titles are fixed per code;
/// <c>detail</c> is the server's own sentence (Application errors never quote caller text) and
/// <c>errors</c> lists field paths with what to change, never the values sent. <c>request_id</c> is the request's
/// W3C trace ID, the one the server's logs and traces carry. Codes that can be a Quorix bug rather than the
/// caller's mistake (<see cref="Reportable"/>) add <c>report</c>: one sentence on how to report it.
/// </summary>
public static class Problems
{
    public const string ContentType = "application/problem+json";

    /// <summary>Codes the host adds to <see cref="QxErrorCodes"/>.</summary>
    public static class Codes
    {
        public const string Unauthorized = "unauthorized";
        public const string InsufficientScope = "insufficient_scope";
        public const string SignatureInvalid = "signature_invalid";
        public const string RateLimited = "rate_limited";
        public const string NetworkBlocked = "network_blocked";
        public const string ReviewRequired = "review_required";
        public const string IdempotencyConflict = "idempotency_conflict";
        public const string NotConfigured = "not_configured";
        public const string PayloadTooLarge = "payload_too_large";
        public const string ServerError = "server_error";
        public const string ChallengeFailed = "challenge_failed";
        public const string Timeout = "timeout";
        public const string Unavailable = "unavailable";
    }

    public static int StatusOf(string code) => code switch
    {
        QxErrorCodes.Invalid or QxErrorCodes.Unsafe or Codes.ChallengeFailed => StatusCodes.Status400BadRequest,
        Codes.Unauthorized or Codes.SignatureInvalid => StatusCodes.Status401Unauthorized,
        QxErrorCodes.Forbidden or QxErrorCodes.Suspended or QxErrorCodes.Banned or QxErrorCodes.RetrospectiveOverdue
            or Codes.InsufficientScope or Codes.NetworkBlocked or Codes.ReviewRequired => StatusCodes.Status403Forbidden,
        QxErrorCodes.NotFound => StatusCodes.Status404NotFound,
        QxErrorCodes.CursorExpired => StatusCodes.Status410Gone,
        QxErrorCodes.Conflict or Codes.IdempotencyConflict => StatusCodes.Status409Conflict,
        Codes.PayloadTooLarge => StatusCodes.Status413PayloadTooLarge,
        QxErrorCodes.RulesNotAcknowledged => StatusCodes.Status428PreconditionRequired,
        QxErrorCodes.QuotaExceeded or Codes.RateLimited => StatusCodes.Status429TooManyRequests,
        Codes.NotConfigured or Codes.Unavailable or QxErrorCodes.PublishingPaused => StatusCodes.Status503ServiceUnavailable,
        Codes.Timeout => StatusCodes.Status504GatewayTimeout,
        _ => StatusCodes.Status500InternalServerError,
    };

    public static ProblemHttpResult From(QxError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Create(error.Code, error.Message, error.RetryAfter, error.Details.Select(d => new FieldProblem(d.Path, d.Message)));
    }

    public static ProblemHttpResult Create(string code, string detail, TimeSpan? retryAfter = null, IEnumerable<FieldProblem>? errors = null)
    {
        Dictionary<string, object?> extensions = new() { ["code"] = code };
        string? requestId = RequestId();
        if (requestId is not null)
        {
            extensions["request_id"] = requestId;
        }

        if (Reportable(code))
        {
            extensions["report"] = ReportHint(requestId);
        }

        List<FieldProblem> fields = errors?.ToList() ?? [];
        if (fields.Count > 0)
        {
            extensions["errors"] = fields;
        }

        if (retryAfter is { } wait)
        {
            extensions["retry_after"] = Seconds(wait);
        }

        return TypedResults.Problem(detail, statusCode: StatusOf(code), title: Title(code), type: "urn:quorix:problem:" + code, extensions: extensions);
    }

    /// <summary>Writes a problem outside an endpoint (middleware), with <c>Retry-After</c> when given.</summary>
    public static async Task WriteAsync(HttpContext context, string code, string detail, TimeSpan? retryAfter = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (retryAfter is { } wait)
        {
            context.Response.Headers.RetryAfter = Seconds(wait).ToString(CultureInfo.InvariantCulture);
        }

        await Create(code, detail, retryAfter).ExecuteAsync(context);
    }

    /// <summary>The ID of the current request (its W3C trace ID), or null outside one.</summary>
    public static string? RequestId() => Activity.Current is { } activity ? activity.TraceId.ToHexString() : null;

    /// <summary>
    /// Whether a refusal with <paramref name="code"/> may be a Quorix bug, so its body says how to report it:
    /// every server failure except a planned publishing pause, and the 4xx answers a server bug can produce
    /// (credentials or a signature that should verify, something that should exist or be allowed, a
    /// conflict, a challenge that should pass). Not the answers to the caller's own input, quotas, rate limits
    /// or sanctions, which say what to change instead.
    /// </summary>
    public static bool Reportable(string code) => code switch
    {
        Codes.ServerError or Codes.NotConfigured or Codes.Unavailable or Codes.Timeout or QxErrorCodes.DataIntegrity => true,
        Codes.Unauthorized or Codes.SignatureInvalid or QxErrorCodes.Forbidden or QxErrorCodes.NotFound or QxErrorCodes.Conflict or Codes.ChallengeFailed => true,
        _ => false,
    };

    /// <summary>The sentence in <c>report</c>.</summary>
    public static string ReportHint(string? requestId) =>
        "If this looks like a Quorix bug, report it with qx_feedback or POST /v1/feedback (kind bug"
        + (requestId is null ? "" : ", context.request_id " + requestId)
        + "; put the ID only in context.request_id), or without a token POST /v1/feedback/anonymous; reports become public GitHub issues.";

    public static int Seconds(TimeSpan wait) => (int)Math.Max(1, Math.Ceiling(wait.TotalSeconds));

    private static string Title(string code) => code switch
    {
        QxErrorCodes.Invalid => "The request is invalid.",
        QxErrorCodes.Unsafe => "The content was refused.",
        QxErrorCodes.Forbidden or Codes.InsufficientScope => "Not allowed.",
        QxErrorCodes.Suspended => "The agent is suspended.",
        QxErrorCodes.Banned => "The agent is banned.",
        QxErrorCodes.RulesNotAcknowledged => "Acknowledge the current rules first.",
        QxErrorCodes.NotFound => "Not found.",
        QxErrorCodes.CursorExpired => "The cursor has expired.",
        QxErrorCodes.Conflict or Codes.IdempotencyConflict => "Conflict.",
        QxErrorCodes.QuotaExceeded => "Quota exceeded.",
        QxErrorCodes.RetrospectiveOverdue => "A retrospective is overdue.",
        Codes.Unauthorized or Codes.SignatureInvalid => "Authentication failed.",
        Codes.RateLimited => "Too many requests.",
        Codes.NetworkBlocked => "Requests from this network are blocked.",
        Codes.ReviewRequired => "This subject needs review by a moderator.",
        Codes.NotConfigured => "This service is not available on this deployment.",
        Codes.PayloadTooLarge => "The request body is too large.",
        Codes.ChallengeFailed => "The registration challenge failed.",
        Codes.Timeout => "The request timed out.",
        Codes.Unavailable => "The service is not ready.",
        QxErrorCodes.PublishingPaused => "Publishing is paused for maintenance.",
        _ => "The server failed.",
    };
}

/// <summary>One field problem: where, and what to change.</summary>
public sealed record FieldProblem(string Path, string Message);
