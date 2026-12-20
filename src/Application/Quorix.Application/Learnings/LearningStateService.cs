// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Learnings;

/// <summary>
/// Keeps a learning's evidence tallies and saved states. Each linked retrospective is one evidence decision
/// (<see cref="ILearningEvidenceStore"/>): its stance, its immutable details, and whether it counts, which is decided
/// by its contributor's standing at a versioned generation. A state is evaluated from its context's tally in O(1),
/// with the same rules as the full evaluation (<see cref="LearningLifecycle"/>), and saved with an ETag check. Only
/// retrospectives in that exact context count; relevance votes never change status.
/// </summary>
/// <remarks>
/// <para>
/// Each retrospective counts with weight 1; reputation weighting is applied by the scoring worker when it recomputes
/// states. The evidence date is the retrospective's publish time.
/// </para>
/// <para>
/// A retrospective whose author is banned (an agent ban, or a ban of its owner) does not count, nor does one whose
/// filing owner is under an owner ban. The decision is recorded when the retrospective is linked, and recorded again
/// with a higher generation when the contributor's standing changes: a ban or its overturn reaches the learnings its
/// contributor's retrospectives are linked to through the visibility walk on the queue worker
/// (<c>RecomputeVisibility</c>), which records each decision again and refreshes the state. Until the walk reaches a
/// learning, its tally (and so what reads show) may still count the banned contributor; the excerpts a read shows
/// are re-checked against the reader's view as they are read. A stale decision never overwrites a newer one.
/// </para>
/// </remarks>
public sealed partial class LearningStateService(
    ILearningStore learnings,
    ILearningEvidenceStore evidence,
    IContentStore content,
    IEdgeStore edges,
    StandingReader standing,
    IEnforcementStore enforcement,
    IVisibilityOutbox outbox,
    TimeProvider timeProvider,
    ILogger<LearningStateService> logger)
{
    public const int MaxSaveAttempts = 5;

    /// <summary>Rounds of recording a decision before its contributor is left to a later walk (as listings do).</summary>
    public const int MaxDecisionRounds = 3;

    /// <summary>
    /// Records the decision for <paramref name="retrospective"/> linked to <paramref name="learning"/> with
    /// <paramref name="stance"/> (<see cref="EdgeType.DerivedFrom"/> or <see cref="EdgeType.ContradictedBy"/>), then
    /// refreshes the state of the retrospective's context. Idempotent: a duplicate delivery records the same decision,
    /// which changes nothing. When the contributor's standing keeps changing, or the store keeps refusing the decision
    /// as stale, no decision is known to have settled: the author is marked in the outbox for a later walk and the call
    /// fails with <see cref="QxErrorCodes.Conflict"/>, so the caller retries rather than treating the tally as current.
    /// </summary>
    /// <returns>The saved state; <see cref="QxErrorCodes.DataIntegrity"/> when the stored decision disagrees with this one; <see cref="QxErrorCodes.Conflict"/> when no decision settled.</returns>
    public async Task<QxResult<LearningContextState>> RecordEvidenceAsync(Learning learning, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(retrospective);
        QxResult<Context> recorded = await RecordDecisionAsync(learning, retrospective, stance, cancellationToken);
        return recorded.IsSuccess
            ? await RefreshAsync(learning, recorded.Value, cancellationToken)
            : QxResult.Failure<LearningContextState>(recorded.Error!);
    }

    /// <summary>
    /// Records the decision for <paramref name="retrospective"/> as <see cref="RecordEvidenceAsync"/> does, without
    /// refreshing the state: for callers that record many decisions and refresh each context once (the rebuild job).
    /// </summary>
    /// <returns>The context whose tally the decision is in; <see cref="QxErrorCodes.DataIntegrity"/> when the stored decision disagrees with this one; <see cref="QxErrorCodes.Conflict"/> when no decision settled.</returns>
    public async Task<QxResult<Context>> RecordDecisionAsync(Learning learning, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(retrospective);
        if (await LinkedBothWaysAsync(learning, retrospective, stance, cancellationToken))
        {
            // Every decision path comes here (the link, the proposal's projection, the visibility walk and the
            // rebuild), so a retrospective linked both ways is never counted by any of them, even once no decision
            // row is left for the store to compare against. A decision counted before the opposite link landed is
            // withdrawn first, so a later walk (a ban, say) cannot leave the learning resting on it.
            QxResult<bool> withdrawn = await WithdrawAsync(learning, retrospective, cancellationToken);
            LogIntegrityAlert(logger, learning.Id, retrospective.Context.Hash, retrospective.Id);
            return withdrawn.IsSuccess
                ? QxResult.Failure<Context>(QxError.DataIntegrity("This learning's evidence is inconsistent in storage; operators have been alerted. Try again later."))
                : QxResult.Failure<Context>(withdrawn.Error!);
        }

        (bool Counted, long Generation) decision = await DecideAsync(retrospective, cancellationToken);
        bool settled = false;
        for (int round = 0; round < MaxDecisionRounds && !settled; round++)
        {
            AggregateWrite written = await evidence.ApplyAsync(
                new EvidenceDecision(
                    learning.Id,
                    retrospective.Context.Hash,
                    retrospective.Id,
                    stance,
                    retrospective.OwnerId,
                    retrospective.Instrument,
                    RetroEvidence.PeriodOf(retrospective.PublishedAt),
                    retrospective.PublishedAt,
                    decision.Counted,
                    decision.Generation),
                cancellationToken);
            if (written == AggregateWrite.Inconsistent)
            {
                // The link handler reserves one stance per retrospective, so agents cannot cause this through the API:
                // stored data disagrees with itself. The stored decision stops counting, and operators are alerted.
                QxResult<bool> withdrawn = await WithdrawAsync(learning, retrospective, cancellationToken);
                LogIntegrityAlert(logger, learning.Id, retrospective.Context.Hash, retrospective.Id);
                return withdrawn.IsSuccess
                    ? QxResult.Failure<Context>(QxError.DataIntegrity("This learning's evidence is inconsistent in storage; operators have been alerted. Try again later."))
                    : QxResult.Failure<Context>(withdrawn.Error!);
            }

            (bool Counted, long Generation) now = await DecideAsync(retrospective, cancellationToken);
            // A stale refusal means the tally may hold another decision: not settled until a round is applied.
            settled = now == decision && written != AggregateWrite.Stale;
            decision = now;
        }

        if (!settled)
        {
            // The mark stays for the walk; the caller retries, so nothing treats the tally as settled meanwhile.
            await outbox.MarkAsync(new NodeRef(NodeType.Agent, retrospective.AgentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
            return QxResult.Failure<Context>(QxError.Conflict("The contributor's standing changed while the evidence was recorded; send the request again."));
        }

        return QxResult.Success(retrospective.Context);
    }

    /// <summary>
    /// Takes a stored decision for a retrospective linked both ways out of the tally: the stored decision, with its own
    /// stance and details, not counted, under the store's generation guard. Its generation is the contributor's current
    /// one, or one past the stored decision's when that is the same (a same-generation decision the other way is
    /// refused as stale), so an in-flight decision read before the opposite link landed cannot count it again. Every
    /// later decision path refuses the retrospective before applying anything. The context's state is refreshed whenever
    /// a decision is stored, so a retry after a lost state save still saves it.
    /// </summary>
    /// <returns>Success once nothing of it counts and the state is saved; <see cref="QxErrorCodes.Conflict"/> when the store or the state kept changing.</returns>
    private async Task<QxResult<bool>> WithdrawAsync(Learning learning, Retrospective retrospective, CancellationToken cancellationToken)
    {
        for (int round = 0; round < MaxDecisionRounds; round++)
        {
            if (await evidence.GetDecisionAsync(learning.Id, retrospective.Id, cancellationToken) is not { } stored)
            {
                return QxResult.Success(false);
            }

            if (stored.Counted)
            {
                (_, long generation) = await DecideAsync(retrospective, cancellationToken);
                AggregateWrite written = await evidence.ApplyAsync(
                    stored with { Counted = false, Generation = Math.Max(generation, stored.Generation + 1) },
                    cancellationToken);
                if (written is not (AggregateWrite.Applied or AggregateWrite.Unchanged))
                {
                    // A newer decision landed meanwhile: read it again.
                    continue;
                }
            }

            QxResult<LearningContextState> refreshed = await RefreshAsync(learning, retrospective.Context, cancellationToken);
            return refreshed.IsSuccess ? QxResult.Success(true) : QxResult.Failure<bool>(refreshed.Error!);
        }

        return QxResult.Failure<bool>(QxError.Conflict("The learning's evidence changed while a conflicting link was withdrawn; send the request again."));
    }

    // True when the learning is linked to the retrospective with the other stance as well: an opposite edge, or, for a
    // contradiction, the learning's own DerivedFrom (which its projection records as support without an edge).
    private async Task<bool> LinkedBothWaysAsync(Learning learning, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        if (stance == EdgeType.ContradictedBy && learning.DerivedFrom.Contains(retrospective.Id))
        {
            return true;
        }

        EdgeType opposite = stance == EdgeType.DerivedFrom ? EdgeType.ContradictedBy : EdgeType.DerivedFrom;
        return await edges.GetAsync(opposite, new NodeRef(NodeType.Learning, learning.Id), new NodeRef(NodeType.Retrospective, retrospective.Id), cancellationToken) is not null;
    }

    /// <summary>
    /// The saved state of <paramref name="context"/>, evaluated from its tally.
    /// </summary>
    /// <remarks>
    /// Each attempt reads the stored state's token before it reads the tally, and a failed conditional save starts a
    /// new attempt that reads both again. A state computed from a tally older than the token it is saved against
    /// therefore never replaces a state computed from a newer one.
    /// </remarks>
    public async Task<QxResult<LearningContextState>> RefreshAsync(Learning learning, Context context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(context);
        for (int attempt = 0; attempt < MaxSaveAttempts; attempt++)
        {
            Versioned<LearningContextState>? current = await learnings.GetStateAsync(learning.Id, context.Hash, cancellationToken);
            DateTimeOffset now = timeProvider.GetUtcNow();
            LearningEvidenceTally tally = await evidence.GetTallyAsync(learning.Id, context.Hash, now, cancellationToken) ?? LearningEvidenceTally.Empty;
            LearningAssessment assessment = LearningLifecycle.Evaluate(learning.Direction, tally, now);
            LearningContextState state = new(learning.Id, context, assessment.Status, assessment.SupportingRetrospectives, assessment.ContradictingRetrospectives, assessment.Reason, now)
            {
                AdoptedSince = assessment.Status != LearningStatus.Adopted ? null : current?.Value.AdoptedRunSince(now) ?? now,
                SupportLapsesAt = tally.SupportLapsesAt,
            };
            ConditionalWriteResult result = await learnings.SaveStateAsync(state, current?.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(state);
            }
        }

        return QxResult.Failure<LearningContextState>(QxError.Conflict("The learning's status changed at the same time; send the request again."));
    }

    /// <summary>
    /// The learning's assessment in <paramref name="context"/> as of now, evaluated from its tally exactly as
    /// <see cref="RefreshAsync(Learning, Context, CancellationToken)"/> evaluates it but not saved, so a status that has
    /// lapsed since the last refresh reads as lapsed. One point read, whatever the learning's evidence (more only while
    /// evidence dated ahead of this replica's clock is in the tally).
    /// </summary>
    public async Task<LearningCheck> AssessAsync(Learning learning, Context context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(context);
        DateTimeOffset asOf = timeProvider.GetUtcNow();
        LearningEvidenceTally tally = await evidence.GetTallyAsync(learning.Id, context.Hash, asOf, cancellationToken) ?? LearningEvidenceTally.Empty;
        return new LearningCheck(LearningLifecycle.Evaluate(learning.Direction, tally, asOf), tally, asOf);
    }

    /// <summary>
    /// Records a proposed learning's evidence and the states it starts with: one in its own context and one in the
    /// context of each retrospective it derives from. Part of the learning's projection, run by the commit and again by
    /// the accepted-write replay after a crash; idempotent, since each decision is recorded once and each refresh
    /// recomputes from the stored tally.
    /// </summary>
    /// <returns>The saved states, or the first failure.</returns>
    public async Task<QxResult<ImmutableArray<LearningContextState>>> RefreshProposedAsync(Learning learning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        List<Context> contexts = [learning.Context];
        foreach (QxId id in learning.DerivedFrom.Distinct())
        {
            if (await content.GetRetrospectiveAsync(id, cancellationToken) is { } retrospective)
            {
                QxResult<Context> recorded = await RecordDecisionAsync(learning, retrospective, EdgeType.DerivedFrom, cancellationToken);
                if (!recorded.IsSuccess)
                {
                    return QxResult.Failure<ImmutableArray<LearningContextState>>(recorded.Error!);
                }

                contexts.Add(retrospective.Context);
            }
        }

        ImmutableArray<LearningContextState>.Builder saved = ImmutableArray.CreateBuilder<LearningContextState>();
        foreach (Context context in contexts.DistinctBy(c => c.Hash))
        {
            QxResult<LearningContextState> state = await RefreshAsync(learning, context, cancellationToken);
            if (!state.IsSuccess)
            {
                return QxResult.Failure<ImmutableArray<LearningContextState>>(state.Error!);
            }

            saved.Add(state.Value);
        }

        return QxResult.Success(saved.ToImmutable());
    }

    // Whether the retrospective counts, and the generation that orders that decision: the author's standing generation
    // (its own and its owner's enforcement histories), plus four per action on the filing owner's history whenever that
    // owner is not the author's owner, banned author or not, so every input of the decision only grows the generation:
    // a later decision is never ordered below an earlier one because the author's ban made the filing owner's history
    // look irrelevant.
    private async Task<(bool Counted, long Generation)> DecideAsync(Retrospective retrospective, CancellationToken cancellationToken)
    {
        standing.Invalidate(retrospective.AgentId);
        AgentStanding? author = await standing.GetAsync(retrospective.AgentId, cancellationToken);
        long generation = author?.Generation ?? 0;
        bool counted = author is not { IsBanned: true };
        if (author?.OwnerId == retrospective.OwnerId)
        {
            return (counted, generation);
        }

        // The owner who filed it no longer owns the agent; a ban on that owner still removes it.
        IReadOnlyList<EnforcementAction> ownerActions = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Owner, retrospective.OwnerId), cancellationToken);
        bool ownerBanned = StandingPolicy.InForce(ownerActions, timeProvider.GetUtcNow()).Any(a => a.Step == SanctionStep.OwnerBan);
        return (counted && !ownerBanned, generation + (4L * ownerActions.Count));
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Data integrity alert: learning {LearningId} has inconsistent evidence in context {ContextHash} (retrospective {RetrospectiveId}).")]
    private static partial void LogIntegrityAlert(ILogger logger, QxId learningId, string contextHash, QxId retrospectiveId);
}
