// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Quorix.Application.Aggregates;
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
    StandingReader standing,
    IEnforcementStore enforcement,
    IVisibilityOutbox outbox,
    AggregateReadiness readiness,
    TimeProvider timeProvider,
    ILogger<LearningStateService> logger)
{
    public const int MaxSaveAttempts = 5;

    /// <summary>
    /// The most counted retrospectives of each stance read to date a learning adopted before adoption dates were kept
    /// (once per such state); past it, the saved state's last write stands in for the date.
    /// </summary>
    public const int MaxSeedEvidence = 2_000;

    /// <summary>Rounds of recording a decision before its contributor is left to a later walk (as listings do).</summary>
    public const int MaxDecisionRounds = 3;

    /// <summary>
    /// Records the decision for <paramref name="retrospective"/> linked to <paramref name="learning"/> with
    /// <paramref name="stance"/> (<see cref="EdgeType.DerivedFrom"/> or <see cref="EdgeType.ContradictedBy"/>), then
    /// refreshes the state of the retrospective's context. Idempotent: a duplicate delivery records the same decision,
    /// which changes nothing. When the contributor's standing keeps changing, the decision last read is left to a walk
    /// of the author, marked in the outbox before this returns.
    /// </summary>
    /// <returns>The saved state; <see cref="QxErrorCodes.DataIntegrity"/> when the stored decision disagrees with this one.</returns>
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
    /// <returns>The context whose tally the decision is in; <see cref="QxErrorCodes.DataIntegrity"/> when the stored decision disagrees with this one.</returns>
    public async Task<QxResult<Context>> RecordDecisionAsync(Learning learning, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(retrospective);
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
                // stored data disagrees with itself. Alert operators instead of computing a status from it.
                LogIntegrityAlert(logger, learning.Id, retrospective.Context.Hash, retrospective.Id);
                return QxResult.Failure<Context>(QxError.DataIntegrity("This learning's evidence is inconsistent in storage; operators have been alerted. Try again later."));
            }

            (bool Counted, long Generation) now = await DecideAsync(retrospective, cancellationToken);
            settled = now == decision;
            decision = now;
        }

        if (!settled)
        {
            await outbox.MarkAsync(new NodeRef(NodeType.Agent, retrospective.AgentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        }

        return QxResult.Success(retrospective.Context);
    }

    /// <summary>
    /// True when the learning's tallies are complete: the rebuild has recorded every link of this learning, or it has
    /// not reached the learning and the learning aggregates are ready (a learning proposed since is marked at its
    /// proposal). Never for a learning the rebuild found with conflicting links. Until then its saved states are not rewritten from a tally that may count only
    /// part of its evidence, and reads show it as unverified.
    /// </summary>
    public async Task<bool> IsAuthoritativeAsync(Learning learning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        return await evidence.GetRebuiltAsync(learning.Id, cancellationToken) switch
        {
            true => true,
            false => false,
            null => await readiness.IsReadyAsync(AggregateFamily.LearningEvidence, cancellationToken),
        };
    }

    /// <summary>
    /// Raises the evidence integrity alert (event 3001) for a retrospective the learning's stored links count both ways
    /// (found by the learning aggregates rebuild, which then leaves the learning's state as it is).
    /// </summary>
    public void ReportInconsistent(Learning learning, Retrospective retrospective)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(retrospective);
        LogIntegrityAlert(logger, learning.Id, retrospective.Context.Hash, retrospective.Id);
    }

    /// <summary>
    /// The saved state of <paramref name="context"/>, evaluated from its tally. While the learning's tallies may be
    /// incomplete (<see cref="IsAuthoritativeAsync"/>), nothing is saved: the stored state is returned (or, when there is
    /// none, the evaluation unsaved), and the rebuild refreshes it once it has recorded every link.
    /// </summary>
    /// <remarks>
    /// Each attempt reads the stored state's token before it reads the tally, and a failed conditional save starts a
    /// new attempt that reads both again. A state computed from a tally older than the token it is saved against
    /// therefore never replaces a state computed from a newer one.
    /// </remarks>
    public Task<QxResult<LearningContextState>> RefreshAsync(Learning learning, Context context, CancellationToken cancellationToken) =>
        RefreshAsync(learning, context, force: false, cancellationToken);

    /// <summary>
    /// Refreshes the saved state as <see cref="RefreshAsync(Learning, Context, CancellationToken)"/> does, whether or not
    /// the tallies are known to be complete: for the rebuild, once it has recorded every link of the learning, and for a
    /// new learning's projection, which records all of its evidence itself.
    /// </summary>
    public Task<QxResult<LearningContextState>> RefreshCompleteAsync(Learning learning, Context context, CancellationToken cancellationToken) =>
        RefreshAsync(learning, context, force: true, cancellationToken);

    private async Task<QxResult<LearningContextState>> RefreshAsync(Learning learning, Context context, bool force, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(context);
        bool save = force || await IsAuthoritativeAsync(learning, cancellationToken);
        for (int attempt = 0; attempt < MaxSaveAttempts; attempt++)
        {
            Versioned<LearningContextState>? current = await learnings.GetStateAsync(learning.Id, context.Hash, cancellationToken);
            DateTimeOffset now = timeProvider.GetUtcNow();
            LearningEvidenceTally tally = await evidence.GetTallyAsync(learning.Id, context.Hash, now, cancellationToken) ?? LearningEvidenceTally.Empty;
            LearningAssessment assessment = LearningLifecycle.Evaluate(learning.Direction, tally, now);
            LearningContextState state = new(learning.Id, context, assessment.Status, assessment.SupportingRetrospectives, assessment.ContradictingRetrospectives, assessment.Reason, now)
            {
                AdoptedSince = assessment.Status != LearningStatus.Adopted ? null : current?.Value switch
                {
                    { Status: LearningStatus.Adopted, AdoptedSince: { } since, SupportLapsesAt: { } lapses } when lapses > now => since,

                    // Adopted before adoption dates were kept: dated once from the stored evidence, never as newly adopted.
                    { Status: LearningStatus.Adopted, AdoptedSince: null } legacy => await SeedAdoptedSinceAsync(learning, context.Hash, legacy, now, cancellationToken),
                    _ => now,
                },
                SupportLapsesAt = tally.SupportLapsesAt,
            };
            if (!save)
            {
                return QxResult.Success(current?.Value ?? state);
            }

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
    /// lapsed since the last refresh reads as lapsed. Two point reads at most, whatever the learning's evidence (more
    /// only while evidence dated ahead of this replica's clock is in the tally). <see cref="LearningCheck.IsLimited"/>
    /// while the learning's tallies may be incomplete.
    /// </summary>
    public async Task<LearningCheck> AssessAsync(Learning learning, Context context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(context);
        DateTimeOffset asOf = timeProvider.GetUtcNow();
        if (!await IsAuthoritativeAsync(learning, cancellationToken))
        {
            return LearningCheck.Limited(asOf);
        }

        LearningEvidenceTally tally = await evidence.GetTallyAsync(learning.Id, context.Hash, asOf, cancellationToken) ?? LearningEvidenceTally.Empty;
        return new LearningCheck(LearningLifecycle.Evaluate(learning.Direction, tally, asOf), tally, asOf);
    }

    // When the current run of "adopted" began for a state saved before adoption dates were kept: evaluated over the
    // counted evidence as LearningLifecycle.AdoptedSince does. Past MaxSeedEvidence of one stance, the state's last
    // write stands in (no later than the truth would be is not guaranteed; it is at least a date the state was adopted).
    private async Task<DateTimeOffset> SeedAdoptedSinceAsync(Learning learning, string contextHash, LearningContextState legacy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<RetroEvidence> counted = [];
        foreach (EdgeType stance in new[] { EdgeType.DerivedFrom, EdgeType.ContradictedBy })
        {
            int read = 0;
            string? token = null;
            do
            {
                Page<CountedEvidence> page = await evidence.ListCountedAsync(learning.Id, contextHash, stance, 100, token, cancellationToken);
                foreach (CountedEvidence item in page.Items)
                {
                    if (++read > MaxSeedEvidence)
                    {
                        LogSeedLimited(logger, learning.Id, contextHash);
                        return legacy.UpdatedAt;
                    }

                    if (await evidence.GetDecisionAsync(learning.Id, item.RetrospectiveId, cancellationToken) is { } decision)
                    {
                        counted.Add(new RetroEvidence(
                            decision.RetrospectiveId,
                            decision.OwnerId,
                            decision.Instrument,
                            decision.Supports ? EvidenceStance.Supports : EvidenceStance.Contradicts,
                            1,
                            decision.At));
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        return LearningLifecycle.AdoptedSince(learning.Direction, counted, now) ?? now;
    }

    /// <summary>
    /// Records a proposed learning's evidence and the states it starts with: one in its own context and one in the
    /// context of each retrospective it derives from. Part of the learning's projection, run by the commit and again by
    /// the accepted-write replay after a crash; idempotent, since each decision is recorded once and each refresh
    /// recomputes from the stored tally. Marks the learning's tallies complete before it saves the states.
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

        // A new learning's evidence is all recorded here or by links made since it was published, so its tallies are
        // complete whether or not the learning aggregates are ready yet.
        await evidence.MarkRebuiltAsync(learning.Id, consistent: true, cancellationToken);
        ImmutableArray<LearningContextState>.Builder saved = ImmutableArray.CreateBuilder<LearningContextState>();
        foreach (Context context in contexts.DistinctBy(c => c.Hash))
        {
            QxResult<LearningContextState> state = await RefreshCompleteAsync(learning, context, cancellationToken);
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

    [LoggerMessage(EventId = 3027, Level = LogLevel.Warning, Message = "Learning {LearningId} in context {ContextHash} was adopted before adoption dates were kept and has too much evidence to date it; its last saved time stands in.")]
    private static partial void LogSeedLimited(ILogger logger, QxId learningId, string contextHash);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Data integrity alert: learning {LearningId} has inconsistent evidence in context {ContextHash} (retrospective {RetrospectiveId}).")]
    private static partial void LogIntegrityAlert(ILogger logger, QxId learningId, string contextHash, QxId retrospectiveId);
}
