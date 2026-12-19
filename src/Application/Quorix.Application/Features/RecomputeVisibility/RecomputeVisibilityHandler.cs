// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RecomputeVisibility;

/// <summary>
/// One step of the walk a ban or an overturn owes. The walk brings two projections in line with the subject's
/// current standing, never with the action that queued it, so steps that run late or out of order converge:
/// <list type="bullet">
/// <item>Owner: queues an agent step for each of a page of the owner's agents.</item>
/// <item>Agent: hides each of a page of the agent's theses from its instrument listing while
/// <see cref="ReadVisibility.IsHiddenAuthor"/> holds for the agent, and restores it otherwise; then queues a
/// retrospective step for each retrospective on those theses. The standing is read again after the page is
/// written, and the page is written again if it changed meanwhile (an overturn landing mid-page).</item>
/// <item>Retrospective: re-evaluates and saves, in the retrospective's context, the state of each of a page of
/// learnings that link it as evidence (<see cref="LearningStateService.RefreshAsync"/>), which counts the
/// retrospective only while its contributor is not banned.</item>
/// </list>
/// A step with more to walk queues its continuation, carrying the outbox token, before it returns; the last
/// step of an owner or agent walk settles the outbox entry it was started from.
/// </summary>
public sealed class RecomputeVisibilityHandler(
    IOwnerStore owners,
    IThesisStore theses,
    IContentStore content,
    IEdgeStore edges,
    ILearningStore learnings,
    IVisibilityQueue queue,
    IVisibilityOutbox outbox,
    StandingReader standing,
    LearningStateService learningStates) : IRequestHandler<RecomputeVisibility, QxResult<VisibilityStep>>
{
    /// <summary>Agents fanned out by one owner step.</summary>
    public const int AgentPageSize = 100;

    /// <summary>Theses hidden or restored by one agent step.</summary>
    public const int ThesisPageSize = 25;

    /// <summary>Evidence links read by one retrospective step; each costs a full refresh of its learning.</summary>
    public const int EvidencePageSize = 10;

    /// <summary>Times an agent page is written again because the standing kept changing, before the step fails and is retried.</summary>
    public const int MaxStandingRounds = 3;

    private const int RetrospectivePageSize = 50;

    public async Task<QxResult<VisibilityStep>> HandleAsync(RecomputeVisibility request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        VisibilityWork work = request.Work;
        return work.Kind switch
        {
            VisibilityWorkKind.Owner => QxResult.Success(await OwnerStepAsync(work, cancellationToken)),
            VisibilityWorkKind.Agent => QxResult.Success(await AgentStepAsync(work, cancellationToken)),
            VisibilityWorkKind.Retrospective => await RetrospectiveStepAsync(work, cancellationToken),
            _ => throw new InvalidOperationException($"Unknown visibility step kind {work.Kind}."),
        };
    }

    private async Task<VisibilityStep> OwnerStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Page<QxId> page = await owners.ListAgentsAsync(work.Id, AgentPageSize, work.ContinuationToken, cancellationToken);
        foreach (QxId agentId in page.Items)
        {
            await queue.EnqueueAsync(VisibilityWork.Start(new NodeRef(NodeType.Agent, agentId), null), null, cancellationToken);
        }

        return await FinishAsync(work, page.ContinuationToken, page.Items.Count, page.Items.Count, cancellationToken);
    }

    private async Task<VisibilityStep> AgentStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Page<Listed<Thesis>> page = await theses.ListByAgentAsync(work.Id, ThesisPageSize, work.ContinuationToken, cancellationToken);
        bool hidden = await IsHiddenAsync(work.Id, cancellationToken);
        for (int round = 0; ; round++)
        {
            foreach (Listed<Thesis> listed in page.Items)
            {
                await (hidden
                    ? theses.HideFromInstrumentListingAsync(listed.Item, cancellationToken)
                    : theses.RestoreToInstrumentListingAsync(listed.Item, cancellationToken));
            }

            bool now = await IsHiddenAsync(work.Id, cancellationToken);
            if (now == hidden)
            {
                break;
            }

            if (round + 1 == MaxStandingRounds)
            {
                throw new InvalidOperationException($"The standing of agent {work.Id} kept changing during a visibility step; it is retried.");
            }

            hidden = now;
        }

        int queued = 0;
        foreach (Listed<Thesis> listed in page.Items)
        {
            string? token = null;
            do
            {
                Page<Retrospective> retrospectives = await content.ListRetrospectivesAsync(listed.Item.Id, RetrospectivePageSize, token, cancellationToken);
                foreach (Retrospective retrospective in retrospectives.Items)
                {
                    await queue.EnqueueAsync(new VisibilityWork(VisibilityWorkKind.Retrospective, retrospective.Id, null), null, cancellationToken);
                    queued++;
                }

                token = retrospectives.ContinuationToken;
            }
            while (token is not null);
        }

        return await FinishAsync(work, page.ContinuationToken, page.Items.Count, queued, cancellationToken);
    }

    private async Task<QxResult<VisibilityStep>> RetrospectiveStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        Retrospective? retrospective = await content.GetRetrospectiveAsync(work.Id, cancellationToken);
        if (retrospective is null)
        {
            return QxResult.Success(new VisibilityStep(0, 0, false));
        }

        // Supporting links first, then contradicting ones: the token names the edge type it continues.
        (EdgeType type, string? storeToken) = ParseEvidenceToken(work.ContinuationToken);
        Page<Edge> page = await edges.ListIncomingAsync(new NodeRef(NodeType.Retrospective, retrospective.Id), type, EvidencePageSize, storeToken, cancellationToken);
        int refreshed = 0;
        foreach (QxId learningId in page.Items.Where(e => e.From.Type == NodeType.Learning).Select(e => e.From.Id).Distinct())
        {
            if (await learnings.GetAsync(learningId, cancellationToken) is not { } learning)
            {
                continue;
            }

            QxResult<LearningContextState> saved = await learningStates.RefreshAsync(learning, retrospective.Context, cancellationToken);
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

    private async Task<VisibilityStep> FinishAsync(VisibilityWork work, string? next, int examined, int queued, CancellationToken cancellationToken)
    {
        if (next is not null)
        {
            await queue.EnqueueAsync(work with { ContinuationToken = next }, null, cancellationToken);
            return new VisibilityStep(examined, queued + 1, false);
        }

        bool settled = work.Outbox is { } token && work.Subject is { } subject && await outbox.CompleteAsync(subject, token, cancellationToken);
        return new VisibilityStep(examined, queued, settled);
    }

    private async Task<bool> IsHiddenAsync(QxId agentId, CancellationToken cancellationToken)
    {
        standing.Invalidate(agentId);
        return ReadVisibility.IsHiddenAuthor(await standing.GetAsync(agentId, cancellationToken));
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
