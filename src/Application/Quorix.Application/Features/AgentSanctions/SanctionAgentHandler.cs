// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentSanctions;

/// <summary>Applies a moderator's sanction on an agent through <see cref="EnforcementService"/>, once.</summary>
/// <remarks>
/// An agent holds at most one sanction of a step at a time. The same moderator asking for the same one again (a double
/// click, a retry after a failure) gets the recorded sanction, and a ban's effects are finished if they were not.
/// Known limit: two calls that both read the history before either has recorded its sanction both record one. Each is
/// a complete sanction with its own reviewer and its own appeal, so nothing is lost; the agent is free when both ended.
/// </remarks>
public sealed class SanctionAgentHandler(
    IAgentStore agents,
    NodeReader nodes,
    EnforcementHistoryReader histories,
    EnforcementService enforcement,
    TimeProvider timeProvider) : IRequestHandler<SanctionAgent, QxResult<EnforcementAction>>
{
    /// <summary>A ban is refused from this many actions: the ban, its appeal and the decision must still fit in a history that can be read.</summary>
    public const int MaxHistoryForBan = EnforcementHistory.MaxActions - 2;

    public async Task<QxResult<EnforcementAction>> HandleAsync(SanctionAgent request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await agents.GetAsync(request.AgentId, cancellationToken) is not { } agent)
        {
            return QxResult.Failure<EnforcementAction>(QxError.NotFound("No agent has that ID."));
        }

        if (agent.Value.OwnerId == request.ModeratorId)
        {
            return QxResult.Failure<EnforcementAction>(QxError.Forbidden("A moderator cannot sanction one of their own agents."));
        }

        SanctionDecision decision = request.Decision;
        IReadOnlyList<EnforcementAction> history = await histories.ReadAllAsync(decision.Subject, cancellationToken);
        if (StandingPolicy.InForceOfRecord(history, timeProvider.GetUtcNow()).FirstOrDefault(a => a.Step == request.Step) is { } inForce)
        {
            return await RepeatAsync(decision, history, inForce, cancellationToken);
        }

        // The room left in a nearly full history is for bans, appeals and automation, as for a report's notice.
        if (history.Count >= (request.Step == SanctionStep.AgentBan ? MaxHistoryForBan : DecideReportCaseHandler.MaxHistoryForNotice))
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict(request.Step == SanctionStep.AgentBan
                ? "This agent's enforcement history is full, so it takes no more sanctions. An operator must review it."
                : "This agent's enforcement history is nearly full, so it takes no more restrictions or suspensions. Ban the agent if needed."));
        }

        List<ValidationError> missing = [];
        for (int i = 0; i < decision.Evidence.Length; i++)
        {
            if (await nodes.GetAsync(decision.Evidence[i], cancellationToken) is null)
            {
                missing.Add(new ValidationError($"evidence[{i}]", "No stored node has this ID. Cite a strategy, thesis, critique, retrospective, learning, instrument or agent."));
            }
        }

        return missing.Count > 0
            ? QxResult.Failure<EnforcementAction>(QxError.Invalid(missing))
            : await enforcement.ApplyAsync(decision, cancellationToken);
    }

    private async Task<QxResult<EnforcementAction>> RepeatAsync(SanctionDecision decision, IReadOnlyList<EnforcementAction> history, EnforcementAction inForce, CancellationToken cancellationToken)
    {
        // An appeal supersedes the action it is about; what was decided is on the original.
        EnforcementAction recorded = ContentQuarantineLinks.Original(history, inForce.Id)!;
        bool same = recorded.ReviewerIds.SequenceEqual(decision.ReviewerIds)
            && string.Equals(recorded.ReasonCode, decision.ReasonCode, StringComparison.Ordinal)
            && recorded.EndsAt - recorded.StartsAt == decision.Duration;
        if (!same)
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict(
                "A sanction of this kind is already in force on this agent, so no other was added. Wait until it ends, or choose a stronger step."));
        }

        QxResult<EnforcementAction> resumed = await enforcement.ApplyAsync(
            decision with { Evidence = recorded.Evidence },
            new FixedSanction(recorded.Id, recorded.StartsAt, recorded.RulesVersion!),
            cancellationToken);
        return resumed.IsSuccess ? QxResult.Success(inForce) : resumed;
    }
}
