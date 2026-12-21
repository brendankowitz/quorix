// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Feedback reports about Quorix itself, per submitter.</summary>
public interface IFeedbackStore
{
    /// <summary>
    /// Stores <paramref name="report"/> unless its submitter (<see cref="FeedbackSubmitter.Key"/>) already sent one with
    /// the same <see cref="FeedbackReport.DuplicateKey"/> received within <paramref name="window"/> before
    /// <see cref="FeedbackReport.ReceivedAt"/> (then that one is returned), or already has <paramref name="limit"/>
    /// reports in that window (then <see cref="FeedbackSubmission.LimitReached.RetryAt"/> is when the count in the window
    /// next drops below <paramref name="limit"/>). Duplicate detection comes first, so a repeat never counts against the limit. Concurrent
    /// submissions by one submitter are serialised: the limit holds and a duplicate is stored at most once. Replaying the
    /// same report (same ID) is a duplicate of itself. The stored report is queued for the public issue sync.
    /// </summary>
    Task<FeedbackSubmission> SubmitAsync(FeedbackReport report, int limit, TimeSpan window, CancellationToken cancellationToken);
}
