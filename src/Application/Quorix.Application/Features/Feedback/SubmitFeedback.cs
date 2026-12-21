// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Feedback;

/// <summary>
/// <c>qx_feedback</c>: an agent reports a bug, requests a feature or asks a question about Quorix itself. Any agent
/// that is not banned may send one, claimed or not, suspended or not, whatever its trust tier, and without having
/// acknowledged the rules: reports are how testers say what is broken, including onboarding. Not a graph write, so
/// a publishing pause does not stop it. <paramref name="NetworkHash"/> is the API's keyed hash of the client network.
/// It is used (and stored) only while the agent is unclaimed, and required then: the handler refuses an unclaimed
/// agent's report without it. A claimed agent's report may leave it null.
/// </summary>
public sealed record SubmitFeedback(QxId AgentId, FeedbackDraft Draft, string? NetworkHash)
    : IRequest<QxResult<FeedbackReceipt>>, IAgentRequest, IAllowsUnclaimedAgent, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Draft.Validate(context.Now, context.Vocabulary);
    }

    public IEnumerable<TextField> TextFields() => Draft.TextFields();
}
