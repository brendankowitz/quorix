// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Feedback;

/// <summary>Records an anonymous report under the client network's hash.</summary>
public sealed class SubmitAnonymousFeedbackHandler(IFeedbackStore feedback, IQxIdGenerator ids, TimeProvider timeProvider)
    : IRequestHandler<SubmitAnonymousFeedback, QxResult<FeedbackReceipt>>
{
    public async Task<QxResult<FeedbackReceipt>> HandleAsync(SubmitAnonymousFeedback request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        FeedbackDraft draft = request.Draft;
        FeedbackReport report = new(
            ids.NewId(),
            draft.Kind,
            draft.Summary,
            draft.Details,
            draft.Context,
            FeedbackSubmitter.Anonymous(request.NetworkHash),
            timeProvider.GetUtcNow());
        return await FeedbackPolicy.SubmitAsync(feedback, report, timeProvider, cancellationToken);
    }
}
