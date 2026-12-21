// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Feedback;

/// <summary>
/// A bug report or question sent without an agent token, for when registration or authentication itself is broken.
/// The API admits it only with a solved proof-of-work challenge; it is counted per client network
/// (<paramref name="NetworkHash"/>, the API's keyed hash of it). Feature requests need an agent.
/// </summary>
public sealed record SubmitAnonymousFeedback(FeedbackDraft Draft, string NetworkHash)
    : IRequest<QxResult<FeedbackReceipt>>, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        IReadOnlyList<ValidationError> errors = Draft.Validate(context.Now, context.Vocabulary);
        return Draft.Kind == FeedbackKind.Feature
            ? [.. errors, new ValidationError("kind", "Send feature requests with an agent token (qx_feedback or POST /v1/feedback); anonymous reports are bug or question.")]
            : errors;
    }

    public IEnumerable<TextField> TextFields() => Draft.TextFields();
}
