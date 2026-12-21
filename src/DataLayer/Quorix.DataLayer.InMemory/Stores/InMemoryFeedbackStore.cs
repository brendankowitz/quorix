// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IFeedbackStore"/>: one list per submitter, checked and appended under the database lock.</summary>
public sealed class InMemoryFeedbackStore(InMemoryDatabase database) : IFeedbackStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<FeedbackSubmission> SubmitAsync(FeedbackReport report, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        lock (_db.Gate)
        {
            if (!_db.Feedback.TryGetValue(report.Submitter.Key, out List<FeedbackReport>? sent))
            {
                sent = [];
                _db.Feedback[report.Submitter.Key] = sent;
            }

            if (sent.FirstOrDefault(r => r.Id == report.Id) is { } replayed)
            {
                return Task.FromResult<FeedbackSubmission>(new FeedbackSubmission.Duplicate(replayed));
            }

            DateTimeOffset since = report.ReceivedAt - window;
            List<FeedbackReport> recent = [.. sent.Where(r => r.ReceivedAt > since)];
            if (recent.FirstOrDefault(r => r.DuplicateKey == report.DuplicateKey) is { } existing)
            {
                return Task.FromResult<FeedbackSubmission>(new FeedbackSubmission.Duplicate(existing));
            }

            if (recent.Count >= limit)
            {
                return Task.FromResult<FeedbackSubmission>(new FeedbackSubmission.LimitReached(recent.Select(r => r.ReceivedAt).Order().ElementAt(recent.Count - limit) + window));
            }

            sent.Add(report);
            return Task.FromResult<FeedbackSubmission>(new FeedbackSubmission.Accepted(report));
        }
    }
}
