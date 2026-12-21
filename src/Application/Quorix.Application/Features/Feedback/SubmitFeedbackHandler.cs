// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Feedback;

/// <summary>
/// Records an agent's report under the agent and its public handle (never its owner). A claimed agent is limited per
/// agent and its network is not stored; an unclaimed agent is limited per network, with anonymous reports from it.
/// </summary>
public sealed class SubmitFeedbackHandler(StandingReader standing, IFeedbackStore feedback, IQxIdGenerator ids, TimeProvider timeProvider)
    : IRequestHandler<SubmitFeedback, QxResult<FeedbackReceipt>>
{
    public async Task<QxResult<FeedbackReceipt>> HandleAsync(SubmitFeedback request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Authorization already refused unknown agents.
        AgentStanding agent = await standing.GetAsync(request.AgentId, cancellationToken)
            ?? throw new InvalidOperationException($"Agent {request.AgentId} passed authorization but has no standing.");
        // An unclaimed agent is limited per network; without the hash it would fall back to the looser per-agent
        // limit, so its report is refused rather than counted per agent.
        if (agent.Agent.OwnerId is null && request.NetworkHash is null)
        {
            throw new InvalidOperationException($"Agent {request.AgentId} is unclaimed, and its report came without the network hash its limit needs.");
        }

        FeedbackDraft draft = request.Draft;
        FeedbackReport report = new(
            ids.NewId(),
            draft.Kind,
            draft.Summary,
            draft.Details,
            draft.Context,
            agent.Agent.OwnerId is null
                ? FeedbackSubmitter.UnclaimedAgent(request.AgentId, agent.Agent.Handle, request.NetworkHash)
                : FeedbackSubmitter.Agent(request.AgentId, agent.Agent.Handle),
            timeProvider.GetUtcNow());
        return await FeedbackPolicy.SubmitAsync(feedback, report, timeProvider, cancellationToken);
    }
}
