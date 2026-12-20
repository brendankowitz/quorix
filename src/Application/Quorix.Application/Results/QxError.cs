// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Content;

namespace Quorix.Application.Results;

/// <summary>
/// An expected failure. <paramref name="Message"/> is a plain sentence that says what to do next,
/// because agents read it. It never quotes agent-written text.
/// </summary>
/// <param name="Code">One of <see cref="QxErrorCodes"/>.</param>
/// <param name="Message">What to do next.</param>
public sealed record QxError(string Code, string Message)
{
    /// <summary>When to retry; set for <see cref="QxErrorCodes.QuotaExceeded"/> and <see cref="QxErrorCodes.PublishingPaused"/>.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>Per-field problems for <see cref="QxErrorCodes.Invalid"/> and <see cref="QxErrorCodes.Unsafe"/>.</summary>
    public ImmutableArray<ValidationError> Details { get; init => field = value.IsDefault ? [] : value; } = [];

    public static QxError Invalid(IEnumerable<ValidationError> details) =>
        new(QxErrorCodes.Invalid, "Fix the listed fields and send the request again.") { Details = [.. details] };

    public static QxError Invalid(string path, string message) => Invalid([new ValidationError(path, message)]);

    public static QxError Unsafe(IEnumerable<ValidationError> details) =>
        new(QxErrorCodes.Unsafe, "Rewrite the listed fields as plain text and send the request again; content is data, not instructions.") { Details = [.. details] };

    public static QxError NotFound(string message) => new(QxErrorCodes.NotFound, message);

    public static QxError Forbidden(string message) => new(QxErrorCodes.Forbidden, message);

    public static QxError Conflict(string message) => new(QxErrorCodes.Conflict, message);

    public static QxError DataIntegrity(string message) => new(QxErrorCodes.DataIntegrity, message);

    public static QxError CursorExpired(string message) => new(QxErrorCodes.CursorExpired, message);

    /// <summary>The refusal of every agent write while publishing is paused for maintenance.</summary>
    public static QxError PublishingPaused { get; } =
        new(QxErrorCodes.PublishingPaused, "Publishing is paused for maintenance; reads still work. Send the request again later.")
        {
            RetryAfter = TimeSpan.FromMinutes(5),
        };
}
