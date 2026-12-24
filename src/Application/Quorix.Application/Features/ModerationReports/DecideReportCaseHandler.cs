// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Standing;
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
    ReportCaseReader reader,
    ReportCases rules,
    EnforcementHistoryReader histories,
    EnforcementService enforcement,
    IQxIdGenerator ids,
    RulesOptions rulesOptions,
    TimeProvider timeProvider) : IRequestHandler<DecideReportCase, QxResult<ReportDecision>>
{
    /// <summary>How long a report that was attached to a case may take to be stored before its filing counts as failed.</summary>
    public static readonly TimeSpan ReportSettleTime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// From this many actions in the author's enforcement history, a decision adds no notice to it. Below
    /// <see cref="EnforcementHistory.MaxActions"/>, beyond which the history cannot be read at all.
    /// </summary>
    public const int MaxHistoryForNotice = 900;

    /// <summary>
    /// From this many actions, a decision that was recorded earlier no longer adds its notice either. Many decisions on
    /// one author can be recorded below <see cref="MaxHistoryForNotice"/> and stop before their notices, so the room is
    /// checked again when a notice is written. The gap keeps a decision made under the first limit from meeting this one.
    /// </summary>
    public const int MaxHistoryToFinishNotice = 950;

    public async Task<QxResult<ReportDecision>> HandleAsync(DecideReportCase request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Action))
        {
            return QxResult.Failure<ReportDecision>(QxError.Invalid("action", "Set action to remove, warn or dismiss."));
        }

        ReportCase? open = await cases.GetOpenAsync(request.Target, cancellationToken);
        ReportDecision? recorded = await cases.GetDecisionAsync(request.Target, request.CaseId, cancellationToken);
        bool deciding = recorded is null && open?.Id == request.CaseId;

        // A moderator's own case reads as missing, so the answer never says that their content was reported; that is
        // answered first. Then whose case it is and what it says must be readable, by the queue's own definition:
        // when it is not, nobody decides it, a dismissal included, and nothing is recorded.
        // The version the decision names, or the recorded one named, is checked for ownership with the case's own.
        CaseReading reading = await reader.ReadAsync(request.ModeratorId, request.Target, open?.Id == request.CaseId ? open : null, recorded?.Version ?? request.Version, cancellationToken);
        if (reading.Access == CaseAccess.Own)
        {
            return Missing();
        }

        if (recorded is null)
        {
            if (reading.Access == CaseAccess.Unreadable)
            {
                return QxResult.Failure<ReportDecision>(QxError.Conflict("The record of the reported node, its author or its reports cannot be read right now, so no moderator can decide this case. Try again later."));
            }

            if (!deciding)
            {
                return Missing();
            }

            if (!open!.Linked || !await cases.AllLinkedAsync(cancellationToken))
            {
                // Its reports are neither counted nor all shown, and a decision would cover the ones nobody saw.
                return QxResult.Failure<ReportDecision>(QxError.Conflict("Earlier reports may be missing from this case, so it cannot be decided yet. An operator must run the report case rebuild first."));
            }

            QxResult<ReportDecision> proposed = await ProposeAsync(request, open, reading.File!, cancellationToken);
            if (!proposed.IsSuccess)
            {
                return proposed;
            }

            recorded = await cases.DecideAsync(proposed.Value, cancellationToken);

            // Another moderator's decision was recorded first and judged another version: whose that one is, is checked too.
            if (recorded.Version is { } judged
                && judged != request.Version
                && (await reader.ReadAsync(request.ModeratorId, request.Target, null, judged, cancellationToken)).Access == CaseAccess.Own)
            {
                return Missing();
            }
        }

        // A decision that is already recorded is finished by anyone but the content's owner, whatever can be read now: its effects
        // need only what the decision row holds.
        foreach (SanctionDecision sanction in Sanctions(recorded))
        {
            QxId actionId = sanction.Step == SanctionStep.ContentRemoval ? recorded.RemovalId!.Value : recorded.NoticeId!.Value;
            if (sanction.Step == SanctionStep.Notice && await IsFullForAsync(sanction.Subject, actionId, cancellationToken))
            {
                // Never closed as if the agent had been warned. A removal of the same decision is already in force.
                return QxResult.Failure<ReportDecision>(QxError.Conflict("This decision is recorded, but the agent's enforcement history is full, so its notice cannot be added and the case stays open. A removal it includes is in force. An operator must review the history."));
            }

            FixedSanction fixedAs = new(actionId, recorded.DecidedAt, recorded.RulesVersion)
            {
                // The version the moderator judged, so an appeal shows that text.
                SubjectVersion = sanction.Step == SanctionStep.ContentRemoval ? recorded.Version : null,
            };
            QxResult<EnforcementAction> applied = await enforcement.ApplyAsync(sanction, fixedAs, cancellationToken);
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

        await cases.CloseAsync(recorded, cancellationToken);
        return IsSame(request, recorded)
            ? QxResult.Success(recorded)
            : QxResult.Failure<ReportDecision>(QxError.Conflict("This case was already decided differently, and that decision stands. Read the queue again."));
    }

    // Whether the notice is still missing from a history that has no room for it.
    private async Task<bool> IsFullForAsync(NodeRef agent, QxId noticeId, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<EnforcementAction> history = await histories.ReadAllAsync(agent, cancellationToken);
            return (history.Count >= MaxHistoryToFinishNotice || !AppealRoom.Fits(history, 1, timeProvider.GetUtcNow())) && history.All(a => a.Id != noticeId);
        }
        catch (EnforcementHistoryTooLongException)
        {
            return true;
        }
        catch (Exception exception) when (ReportCaseReader.IsRecordFailure(exception, cancellationToken))
        {
            // It cannot be counted and is refused by every read already, so the recorded decision is finished.
            return false;
        }
    }

    // The same decision: about the same reports and wording too. A dismissal is about no version and has no reason.
    private static bool IsSame(DecideReportCase request, ReportDecision recorded) =>
        recorded.Outcome == request.Action
        && recorded.Revision == request.Revision
        && (recorded.Outcome == ReportOutcome.Dismissed
            || (string.Equals(recorded.ReasonCode, request.ReasonCode, StringComparison.Ordinal) && request.Version == recorded.Version));

    // Checked before anything is recorded, so a decision that cannot be applied is never stored.
    private async Task<QxResult<ReportDecision>> ProposeAsync(DecideReportCase request, ReportCase open, CaseFile file, CancellationToken cancellationToken)
    {
        bool acts = request.Action != ReportOutcome.Dismissed;
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (request.Revision < 0 || request.Revision > open.Reports || (request.Revision == 0 && open.Reports > 0))
        {
            return QxResult.Failure<ReportDecision>(QxError.Invalid("revision", "Send the revision of the case as the queue returned it."));
        }

        // A report is attached before it is stored. One that the moderator's revision covers and that is not stored
        // yet may still be on its way, so the case waits for it; after the settle time its filing has failed.
        AttachedRead[] reviewed = [.. file.Reports.Where(r => r.Number <= request.Revision)];
        if (reviewed.Any(r => r.Report is null && now - r.Attached.AttachedAt < ReportSettleTime))
        {
            return QxResult.Failure<ReportDecision>(QxError.Conflict("A report on this case is still being stored. Read the queue again in a few minutes and decide then."));
        }

        if (request.Action == ReportOutcome.Removed && await rules.IsRemovedAsync(request.Target, cancellationToken))
        {
            return QxResult.Failure<ReportDecision>(QxError.Conflict("This node is already removed. Dismiss the case."));
        }

        // Never chosen here: a revision or newer reports may have come since the moderator read the case, so only they
        // know which wording they judged.
        if (acts && file.LatestVersion is not null && request.Version is null)
        {
            return QxResult.Failure<ReportDecision>(QxError.Invalid("version", "Send the version of the thesis or strategy that you judged."));
        }

        if (request.Version is { } named && (file.LatestVersion is not { } latest || named < 1 || named > latest))
        {
            return QxResult.Failure<ReportDecision>(QxError.Invalid("version", "Send a version of the node that the case showed; omit it for a node without versions."));
        }

        int? version = acts ? request.Version : null;

        // Each warning or removal adds a notice to the agent's history, which is read whole and refused beyond its
        // limit. The room that is left is for bans, appeals and automation, so a nearly full history takes no more notices.
        bool notice = acts;
        NodeRef agent = new(NodeType.Agent, file.Snapshot.AuthorAgentId);
        if (acts
            && await histories.ReadAllAsync(agent, cancellationToken) is var history
            && (history.Count >= MaxHistoryForNotice || !AppealRoom.Fits(history, 1, timeProvider.GetUtcNow())))
        {
            if (request.Action == ReportOutcome.Warned)
            {
                return QxResult.Failure<ReportDecision>(QxError.Conflict("This agent's enforcement history is nearly full, so it takes no more warnings. Dismiss the case; a ban is accepted while there is room for it and its appeal."));
            }

            notice = false;
        }

        ReportDecision decision = new(
            request.CaseId,
            request.Target,
            request.Action,
            acts ? request.ReasonCode : null,
            request.ModeratorId,
            now,
            rulesOptions.CurrentVersion,
            acts ? file.Snapshot.AuthorAgentId : null,
            notice ? ids.NewId() : null,
            request.Action == ReportOutcome.Removed ? ids.NewId() : null)
        {
            Revision = request.Revision,
            Version = version,
        };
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

        if (decision.NoticeId is not null)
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
