// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What <see cref="IFeedbackStore.SubmitAsync"/> did with a report.</summary>
public abstract record FeedbackSubmission
{
    private FeedbackSubmission()
    {
    }

    /// <summary>The report was stored.</summary>
    public sealed record Accepted(FeedbackReport Report) : FeedbackSubmission;

    /// <summary>The submitter already sent a report with the same kind and summary in the window; nothing was stored.</summary>
    public sealed record Duplicate(FeedbackReport Existing) : FeedbackSubmission;

    /// <summary>The submitter already sent the most reports the window allows; nothing was stored.</summary>
    /// <param name="RetryAt">
    /// When enough reports leave the window to fall below the limit asked for: the expiry of the report at index
    /// <c>count - limit</c> in receipt order. Submitters sharing a key can have different limits, so this is not always the oldest.
    /// </param>
    public sealed record LimitReached(DateTimeOffset RetryAt) : FeedbackSubmission;
}
