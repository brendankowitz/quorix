// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Quorix.Application.Enforcement;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RecomputeVisibility;

/// <summary>
/// One bounded step of a visibility walk. The walk brings two projections in line with the standing stored now,
/// never with the action that queued it, so steps that run late or out of order converge:
/// <list type="bullet">
/// <item>Owner: a page of the owner's agents; each gets an agent walk.</item>
/// <item>Agent: a page of the agent's theses; each has its instrument listing, its direction entry and the agent's
/// inclusion in the instrument's track record reconciled (<see cref="ListingReconciler"/>) and gets a thesis walk.</item>
/// <item>Thesis: a page of the thesis's retrospectives; each gets a retrospective walk.</item>
/// <item>Retrospective: a page of the learnings that link it as evidence; each records the retrospective's evidence
/// decision again at the contributor's current generation, which counts it only while its contributor is not banned,
/// and has its state in the retrospective's context re-evaluated from the tally and saved
/// (<see cref="LearningStateService.RecordEvidenceAsync"/>).</item>
/// </list>
/// </summary>
/// <remarks>
/// Every walk settles its own obligation (<see cref="VisibilityWork.Mark"/>) at its last step and at the
/// generation it was queued for. A child gets its own obligation, marked before it is queued and before the parent
/// can settle, so a lost or poisoned child is restarted by the outbox sweep, not forgotten. A walk not yet confirmed
/// first finishes its cause's recorded effects (an overturn's tier restores, a ban's) and stops without settling if
/// the cause is not recorded; the sweep drops that obligation once it is old enough.
/// </remarks>
public sealed class RecomputeVisibilityHandler(
    IOwnerStore owners,
    IThesisStore theses,
    IContentStore content,
    IEdgeStore edges,
    ILearningStore learnings,
    IVisibilityQueue queue,
    IVisibilityOutbox outbox,
    EnforcementService enforcement,
    ListingReconciler listings,
    LearningStateService learningStates,
    TimeProvider timeProvider) : IRequestHandler<RecomputeVisibility, QxResult<VisibilityStep>>
{
    /// <summary>Agents fanned out by one owner step.</summary>
    public const int AgentPageSize = 100;

    /// <summary>Theses reconciled by one agent step.</summary>
    public const int ThesisPageSize = 25;

    /// <summary>Retrospectives fanned out by one thesis step.</summary>
    public const int RetrospectivePageSize = 50;

    /// <summary>Evidence links read by one retrospective step; each costs a full refresh of its learning.</summary>
    public const int EvidencePageSize = 10;

    public async Task<QxResult<VisibilityStep>> HandleAsync(RecomputeVisibility request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        VisibilityWork work = request.Work;
        if (!work.Confirmed && work.Mark.Cause is { } cause)
        {
            if (!await enforcement.FinishRecordedEffectsAsync(cause, cancellationToken))
            {
                return QxResult.Success(new VisibilityStep(0, 0, false));
            }

            work = work with { Confirmed = true };
        }

        NodeRef subject = work.Mark.Subject;
        return subject.Type switch
        {
            NodeType.Owner => QxResult.Success(await OwnerStepAsync(work, cancellationToken)),
            NodeType.Agent => QxResult.Success(await AgentStepAsync(work, cancellationToken)),
            NodeType.Thesis => QxResult.Success(await ThesisStepAsync(work, cancellationToken)),
            NodeType.Retrospective => await RetrospectiveStepAsync(work, cancellationToken),
            _ => throw new InvalidOperationException($"A visibility walk cannot start from a {subject.Type}."),
        };
    }

    private async Task<VisibilityStep> OwnerStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Page<QxId> page = await owners.ListAgentsAsync(work.Mark.Subject.Id, AgentPageSize, work.ContinuationToken, cancellationToken);
        foreach (QxId agentId in page.Items)
        {
            await StartChildAsync(work, new NodeRef(NodeType.Agent, agentId), cancellationToken);
        }

        return await FinishAsync(work, page.ContinuationToken, page.Items.Count, page.Items.Count, cancellationToken);
    }

    private async Task<VisibilityStep> AgentStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Page<Listed<Thesis>> page = await theses.ListByAgentAsync(work.Mark.Subject.Id, ThesisPageSize, work.ContinuationToken, cancellationToken);
        foreach (Listed<Thesis> listed in page.Items)
        {
            await listings.ReconcileAsync(listed.Item, cancellationToken);
            await StartChildAsync(work, new NodeRef(NodeType.Thesis, listed.Item.Id), cancellationToken);
        }

        return await FinishAsync(work, page.ContinuationToken, page.Items.Count, page.Items.Count, cancellationToken);
    }

    private async Task<VisibilityStep> ThesisStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Page<Retrospective> page = await content.ListRetrospectivesAsync(work.Mark.Subject.Id, RetrospectivePageSize, work.ContinuationToken, cancellationToken);
        foreach (Retrospective retrospective in page.Items)
        {
            await StartChildAsync(work, new NodeRef(NodeType.Retrospective, retrospective.Id), cancellationToken);
        }

        return await FinishAsync(work, page.ContinuationToken, page.Items.Count, page.Items.Count, cancellationToken);
    }

    private async Task<QxResult<VisibilityStep>> RetrospectiveStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Retrospective? retrospective = await content.GetRetrospectiveAsync(work.Mark.Subject.Id, cancellationToken);
        if (retrospective is null)
        {
            return QxResult.Success(await FinishAsync(work, null, 0, 0, cancellationToken));
        }

        // Supporting links first, then contradicting ones: the token names the edge type it continues.
        (EdgeType type, string? storeToken) = ParseEvidenceToken(work.ContinuationToken);
        Page<Edge> page = await edges.ListIncomingAsync(work.Mark.Subject, type, EvidencePageSize, storeToken, cancellationToken);
        int refreshed = 0;
        foreach (QxId learningId in page.Items.Where(e => e.From.Type == NodeType.Learning).Select(e => e.From.Id).Distinct())
        {
            if (await learnings.GetAsync(learningId, cancellationToken) is not { } learning)
            {
                continue;
            }

            QxResult<LearningContextState> saved = await learningStates.RecordEvidenceAsync(learning, retrospective, type, cancellationToken);
            if (!saved.IsSuccess && saved.Error!.Code != QxErrorCodes.DataIntegrity)
            {
                // Contended: leave the message so the step is retried. Inconsistent evidence was alerted by the
                // service and is skipped, so one bad learning does not hold back the others.
                return QxResult.Failure<VisibilityStep>(saved.Error);
            }

            refreshed++;
        }

        string? next = page.ContinuationToken is { } more
            ? EvidenceToken(type, more)
            : type == EdgeType.DerivedFrom ? EvidenceToken(EdgeType.ContradictedBy, null) : null;
        return QxResult.Success(await FinishAsync(work, next, refreshed, 0, cancellationToken));
    }

    // The child's obligation is durable before its message is queued and before this walk can settle its own.
    private async Task StartChildAsync(VisibilityWork parent, NodeRef child, CancellationToken cancellationToken)
    {
        VisibilityMark mark = await outbox.MarkAsync(child, parent.Mark.Cause, true, timeProvider.GetUtcNow(), cancellationToken);
        await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
    }

    private async Task<VisibilityStep> FinishAsync(VisibilityWork work, string? next, int examined, int queued, CancellationToken cancellationToken)
    {
        if (next is not null)
        {
            await queue.EnqueueAsync(work with { ContinuationToken = next }, null, cancellationToken);
            return new VisibilityStep(examined, queued + 1, false);
        }

        return new VisibilityStep(examined, queued, await outbox.CompleteAsync(work.Mark, cancellationToken));
    }

    private static string EvidenceToken(EdgeType type, string? storeToken) =>
        ((int)type).ToString(CultureInfo.InvariantCulture) + ":" + storeToken;

    private static (EdgeType Type, string? StoreToken) ParseEvidenceToken(string? token)
    {
        if (token is null)
        {
            return (EdgeType.DerivedFrom, null);
        }

        int colon = token.IndexOf(':', StringComparison.Ordinal);
        EdgeType type = colon > 0 && int.TryParse(token.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            && (EdgeType)value is EdgeType.DerivedFrom or EdgeType.ContradictedBy
                ? (EdgeType)value
                : throw new ArgumentException("The retrospective step's continuation token is malformed.", nameof(token));
        return (type, colon + 1 == token.Length ? null : token[(colon + 1)..]);
    }
}
