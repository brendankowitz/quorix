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
    /// <param name="RetryAt">When the oldest report in the window leaves it.</param>
    public sealed record LimitReached(DateTimeOffset RetryAt) : FeedbackSubmission;
}
