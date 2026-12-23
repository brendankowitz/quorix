// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// Records the decision, applies it through <see cref="EnforcementService"/> and closes the case, in that order.
/// </summary>
/// <remarks>
/// The decision row is inserted if absent and holds every ID and time its effects need, so of two decisions on one
/// case exactly one is recorded, and whoever calls next (a second click, a retry, another moderator, a call after
/// a crash) applies that recorded decision again, which builds the identical actions and changes nothing. The case
/// stays in the queue until its effects are done. A caller whose own request differs from the recorded decision is
/// told so with a conflict, after the recorded one has been finished.
/// </remarks>
public sealed class DecideReportCaseHandler(
    IReportCaseStore cases,
    IContentQuarantineStore pointers,
    NodeReader nodes,
    ReportCases rules,
    EnforcementService enforcement,
    IQxIdGenerator ids,
    RulesOptions rulesOptions,
    TimeProvider timeProvider) : IRequestHandler<DecideReportCase, QxResult<ReportDecision>>
{
    public async Task<QxResult<ReportDecision>> HandleAsync(DecideReportCase request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Action))
        {
            return QxResult.Failure<ReportDecision>(QxError.Invalid("action", "Set action to remove, warn or dismiss."));
        }

        // A moderator's own case reads as missing, so the answer never says that their content was reported.
        // Whose case it is must be known first: when the node or its author cannot be read it may be this
        // moderator's own, so nobody decides it, a dismissal included.
        if (await nodes.GetAsync(request.Target, cancellationToken) is not { } snapshot
            || await rules.IsOwnAsync(request.ModeratorId, snapshot, cancellationToken) is not { } own)
        {
            return QxResult.Failure<ReportDecision>(QxError.Conflict("The reported node or its author cannot be read right now, so no moderator can decide this case. Try again later."));
        }

        if (own)
        {
            return Missing();
        }

        ReportDecision? recorded = await cases.GetDecisionAsync(request.Target, request.CaseId, cancellationToken);
        if (recorded is null)
        {
            if (await cases.GetOpenAsync(request.Target, cancellationToken) is not { } open || open.Id != request.CaseId)
            {
                return Missing();
            }

            QxResult<ReportDecision> proposed = await ProposeAsync(request, snapshot, cancellationToken);
            if (!proposed.IsSuccess)
            {
                return proposed;
            }

            recorded = await cases.DecideAsync(proposed.Value, cancellationToken);
        }

        foreach (SanctionDecision sanction in Sanctions(recorded))
        {
            QxId actionId = sanction.Step == SanctionStep.ContentRemoval ? recorded.RemovalId!.Value : recorded.NoticeId!.Value;
            QxResult<EnforcementAction> applied = await enforcement.ApplyAsync(sanction, new FixedSanction(actionId, recorded.DecidedAt, recorded.RulesVersion), cancellationToken);
            if (!applied.IsSuccess)
            {
                return QxResult.Failure<ReportDecision>(applied.Error!);
            }

            // The owner's account finds a content sanction through this pointer under the author, as it finds a
            // content quarantine. Inserted again on a retry; the pointer rebuild job repairs one a crash left out.
            if (sanction.Step == SanctionStep.ContentRemoval
                && await pointers.TryAddAsync(new ContentQuarantinePointer(recorded.AuthorAgentId!.Value, actionId, recorded.Target, recorded.DecidedAt), cancellationToken) == WriteOutcome.Conflict)
            {
                throw new InvalidOperationException($"The pointer for removal {actionId} already names a different action.");
            }
        }

        await cases.CloseAsync(recorded.Target, recorded.CaseId, cancellationToken);
        return recorded.Outcome == request.Action && (recorded.Outcome == ReportOutcome.Dismissed || string.Equals(recorded.ReasonCode, request.ReasonCode, StringComparison.Ordinal))
            ? QxResult.Success(recorded)
            : QxResult.Failure<ReportDecision>(QxError.Conflict("This case was already decided differently, and that decision stands. Read the queue again."));
    }

    // Checked against SanctionPolicy before anything is recorded, so a decision that cannot be applied is never stored.
    private async Task<QxResult<ReportDecision>> ProposeAsync(DecideReportCase request, NodeSnapshot snapshot, CancellationToken cancellationToken)
    {
        bool acts = request.Action != ReportOutcome.Dismissed;

        if (request.Action == ReportOutcome.Removed && await rules.IsRemovedAsync(request.Target, cancellationToken))
        {
            return QxResult.Failure<ReportDecision>(QxError.Conflict("This node is already removed. Dismiss the case."));
        }

        ReportDecision decision = new(
            request.CaseId,
            request.Target,
            request.Action,
            acts ? request.ReasonCode : null,
            request.ModeratorId,
            timeProvider.GetUtcNow(),
            rulesOptions.CurrentVersion,
            acts ? snapshot.AuthorAgentId : null,
            acts ? ids.NewId() : null,
            request.Action == ReportOutcome.Removed ? ids.NewId() : null);
        List<ValidationError> errors = [.. Sanctions(decision).SelectMany(SanctionPolicy.Validate).DistinctBy(e => (e.Path, e.Message))];
        return errors.Count > 0
            ? QxResult.Failure<ReportDecision>(QxError.Invalid(errors.Select(e => e.Path == "subject"
                ? new ValidationError("action", "Only content can be removed: a strategy, thesis, critique, retrospective or learning. Warn the agent, or dismiss the case.")
                : e)))
            : QxResult.Success(decision);
    }

    // The removal first: the notice names it, and must never point at a removal that was not recorded.
    private static IEnumerable<SanctionDecision> Sanctions(ReportDecision decision)
    {
        if (decision.Outcome == ReportOutcome.Removed)
        {
            yield return new SanctionDecision(decision.Target, SanctionStep.ContentRemoval, decision.ReasonCode!, [decision.Target], DecisionMaker.Human, [decision.ModeratorId], null);
        }

        if (decision.Outcome is ReportOutcome.Removed or ReportOutcome.Warned)
        {
            yield return new SanctionDecision(
                new NodeRef(NodeType.Agent, decision.AuthorAgentId!.Value),
                SanctionStep.Notice,
                decision.ReasonCode!,
                decision.RemovalId is { } removal ? RemovalNotices.Evidence(decision.Target, removal) : [decision.Target],
                DecisionMaker.Human,
                [decision.ModeratorId],
                null);
        }
    }

    private static QxResult<ReportDecision> Missing() =>
        QxResult.Failure<ReportDecision>(QxError.NotFound("No open report case has that target and case ID. Read the queue again."));
}
