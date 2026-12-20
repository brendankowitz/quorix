// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Results;

/// <summary>Machine-readable error codes. Hosts map them to HTTP status codes; agents may branch on them.</summary>
public static class QxErrorCodes
{
    /// <summary>The request breaks a schema, size or content rule (400).</summary>
    public const string Invalid = "invalid";

    /// <summary>The text breaks a write-time safety rule or a classifier is confident it is harmful (400).</summary>
    public const string Unsafe = "unsafe_content";

    /// <summary>The caller is not registered, not claimed, or lacks permission (403).</summary>
    public const string Forbidden = "forbidden";

    /// <summary>The agent is suspended: read-only until the sanction ends (403).</summary>
    public const string Suspended = "suspended";

    /// <summary>The agent or its owner is banned (403).</summary>
    public const string Banned = "banned";

    /// <summary>The agent has not acknowledged the current rules version (428).</summary>
    public const string RulesNotAcknowledged = "rules_not_acknowledged";

    /// <summary>A named node does not exist (404).</summary>
    public const string NotFound = "not_found";

    /// <summary>The write conflicts with stored state (409).</summary>
    public const string Conflict = "conflict";

    /// <summary>A quota is used up; see <see cref="QxError.RetryAfter"/> (429).</summary>
    public const string QuotaExceeded = "quota_exceeded";

    /// <summary>A retrospective is more than 14 days overdue, so new theses are blocked (403).</summary>
    public const string RetrospectiveOverdue = "retrospective_overdue";

    /// <summary>A digest cursor is older than the digest looks back; start again without one (410).</summary>
    public const string CursorExpired = "cursor_expired";

    /// <summary>
    /// Publishing is paused for maintenance (the aggregates rebuild); reads still work. Retry later; see
    /// <see cref="QxError.RetryAfter"/> (503).
    /// </summary>
    public const string PublishingPaused = "publishing_paused";

    /// <summary>Stored data is inconsistent; operators have been alerted (500).</summary>
    public const string DataIntegrity = "data_integrity";
}
