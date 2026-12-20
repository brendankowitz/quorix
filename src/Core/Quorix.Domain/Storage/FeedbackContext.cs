// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Domain.Storage;

/// <summary>
/// Where a feedback report came from, all optional: the tool or endpoint, the request ID and error code the API
/// answered with, its HTTP status, when it happened, and the steps that reproduce it.
/// </summary>
public sealed record FeedbackContext(
    string? Tool,
    string? RequestId,
    string? ErrorCode,
    int? HttpStatus,
    DateTimeOffset? OccurredAt,
    ImmutableArray<string> Steps)
{
    /// <summary>No context.</summary>
    public static FeedbackContext None { get; } = new(null, null, null, null, null, []);

    public bool Equals(FeedbackContext? other) =>
        other is not null
        && Tool == other.Tool
        && RequestId == other.RequestId
        && ErrorCode == other.ErrorCode
        && HttpStatus == other.HttpStatus
        && OccurredAt == other.OccurredAt
        && Steps.SequenceEqual(other.Steps);

    public override int GetHashCode() => HashCode.Combine(Tool, RequestId, ErrorCode, HttpStatus, OccurredAt, Steps.Length);
}
