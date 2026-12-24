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
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentSanctions;

/// <summary>Applies a moderator's sanction on an agent through <see cref="EnforcementService"/>, once.</summary>
/// <remarks>
/// An agent holds at most one sanction of a step at a time. The same moderator asking for the same one again (a double
/// click, a retry after a failure) gets the recorded sanction, and a ban's effects are finished if they were not.
/// Known limit: two calls that both read the history before either has recorded its sanction both record one. Each is
/// a complete sanction with its own reviewer and its own appeal, so nothing is lost; the agent is free when both ended.
/// Each counts the room left in the history without the other, so in the last few rows they can fill it.
/// A storage fault between the two writes of a new sanction leaves one that is not in the agent's history: it is never in
/// force and no list shows it, and the retry applies a sanction of its own.
/// </remarks>
public sealed class SanctionAgentHandler(
    IAgentStore agents,
    NodeReader nodes,
    EnforcementHistoryReader histories,
    EnforcementService enforcement,
    TimeProvider timeProvider) : IRequestHandler<SanctionAgent, QxResult<EnforcementAction>>
{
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
        EnforcementAction[] inForce = [.. StandingPolicy.InForceOfRecord(history, timeProvider.GetUtcNow()).Where(a => a.Step == request.Step)];
        if (inForce.Length > 0)
        {
            return await RepeatAsync(decision, history, inForce, cancellationToken);
        }

        // The room left in a nearly full history is for bans, appeals and automation, as for a report's notice.
        if (history.Count + RowsOwed(history) + 3 > EnforcementHistory.MaxActions
            || (request.Step != SanctionStep.AgentBan && history.Count >= DecideReportCaseHandler.MaxHistoryForNotice))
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

    // The rows that the appeals of earlier sanctions can still add: a decision, and before it the appeal if none was filed.
    // They, the new sanction, its appeal and its decision must fit in a history that can be read.
    private int RowsOwed(IReadOnlyList<EnforcementAction> history)
    {
        HashSet<QxId> superseded = [.. history.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        DateTimeOffset appealable = timeProvider.GetUtcNow() - SanctionPolicy.AppealWindow;
        return history.Where(a => a.Step != SanctionStep.Notice && !superseded.Contains(a.Id)).Sum(a => a.Appeal switch
        {
            AppealState.Requested => 1,
            AppealState.None when a.StartsAt >= appealable => 2,
            _ => 0,
        });
    }

    private async Task<QxResult<EnforcementAction>> RepeatAsync(SanctionDecision decision, IReadOnlyList<EnforcementAction> history, EnforcementAction[] inForce, CancellationToken cancellationToken)
    {
        // More than one only after two calls at the same moment. An appeal supersedes the action it is about; what was
        // decided is on the original.
        foreach (EnforcementAction current in inForce)
        {
            EnforcementAction recorded = ContentQuarantineLinks.Original(history, current.Id)!;
            if (recorded.ReviewerIds.SequenceEqual(decision.ReviewerIds)
                && string.Equals(recorded.ReasonCode, decision.ReasonCode, StringComparison.Ordinal)
                && recorded.Evidence.SequenceEqual(decision.Evidence)
                && recorded.EndsAt - recorded.StartsAt == decision.Duration)
            {
                QxResult<EnforcementAction> resumed = await enforcement.ApplyAsync(
                    decision,
                    new FixedSanction(recorded.Id, recorded.StartsAt, recorded.RulesVersion!),
                    cancellationToken);
                return resumed.IsSuccess ? QxResult.Success(current) : resumed;
            }
        }

        return QxResult.Failure<EnforcementAction>(QxError.Conflict(
            "A sanction of this kind is already in force on this agent, so no other was added. Wait until it ends, or choose a stronger step."));
    }
}
