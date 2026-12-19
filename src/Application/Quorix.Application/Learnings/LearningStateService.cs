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

    // Pages of each stance read for that date, empty ones included (a store may return one with a token).
    private const int MaxSeedPages = 40;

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
                // stored data disagrees with itself. Alert operators instead of computing a status from it, and keep the
                // learning unverified until a rebuild begun after this verifies it.
                LogIntegrityAlert(logger, learning.Id, retrospective.Context.Hash, retrospective.Id);
                await evidence.MarkInconsistentAsync(learning.Id, timeProvider.GetUtcNow(), cancellationToken);
                return QxResult.Failure<Context>(QxError.DataIntegrity("This learning's evidence is inconsistent in storage; operators have been alerted. Try again later."));
            }

            (bool Counted, long Generation) now = await DecideAsync(retrospective, cancellationToken);
            // A stale refusal means the tally may hold another decision: not settled until a round is applied.
            settled = now == decision && written != AggregateWrite.Stale;
            decision = now;
        }

        if (!settled)
        {
            await outbox.MarkAsync(new NodeRef(NodeType.Agent, retrospective.AgentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        }

        return QxResult.Success(retrospective.Context);
    }

    /// <summary>
    /// True only when the learning's tallies carry an explicit completeness mark written in the current reset epoch: the
    /// rebuild recorded every link of this learning, or the learning was proposed (or its proposal replayed while the
    /// learning aggregates were ready) with every link recorded as it was made. Never without a mark, whatever the
    /// family's readiness, never for a mark of an earlier epoch (a reset cleared what it vouched for, so a stale pass or
    /// a write that straddled the clearing cannot vouch for the new tallies), and never while its tallies are in doubt
    /// (conflicting links found by the rebuild or a link, or a rebuild that failed on it) until a later rebuild verifies
    /// it. Until then its saved states are not rewritten from a tally that may count only part of its evidence, and
    /// reads show it as unverified. The epoch is read uncached, so a mark is refused as soon as a reset clears.
    /// </summary>
    public async Task<bool> IsAuthoritativeAsync(Learning learning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        return await AuthorityAsync(learning, cancellationToken) == Authority.Authoritative;
    }

    // Whether the learning's tallies are authoritative, and whether they can be read at all: not while a reset is in
    // progress, when the aggregates may be deleted at any moment. The reset state is read first, uncached, and the mark
    // only when none is; a read of the mark that fails is taken as the reset's deletion only when a reset is in progress
    // once it failed, so any other storage failure still propagates. Then the state again, for the epoch the mark must
    // carry.
    private async Task<Authority> AuthorityAsync(Learning learning, CancellationToken cancellationToken)
    {
        AggregateResetState state = await readiness.GetResetStateAsync(cancellationToken);
        if (state.Resetting)
        {
            return Authority.Unavailable;
        }

        LearningMark? mark;
        try
        {
            mark = await evidence.GetMarkAsync(learning.Id, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if ((await readiness.GetResetStateAsync(cancellationToken)).Resetting)
            {
                return Authority.Unavailable;
            }

            throw;
        }

        // The epoch read after the mark: a reset that began or cleared since the mark was written moved it on, so a mark
        // it made stale never passes.
        AggregateResetState after = await readiness.GetResetStateAsync(cancellationToken);
        return after.Resetting ? Authority.Unavailable
            : mark is { Consistent: true } && mark.Epoch == after.Epoch ? Authority.Authoritative
            : Authority.Limited;
    }

    private enum Authority
    {
        Authoritative,
        Limited,
        Unavailable,
    }

    /// <summary>
    /// Raises the evidence integrity alert (event 3001) for a retrospective the learning's stored links count both ways
    /// (found by the learning aggregates rebuild, which then marks the learning in doubt and leaves its state as it is).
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
    public async Task<QxResult<LearningContextState>> RefreshAsync(Learning learning, Context context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(context);
        bool save = await IsAuthoritativeAsync(learning, cancellationToken);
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
                    { } saved when saved.AdoptedRunSince(now) is { } since => since,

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
        switch (await AuthorityAsync(learning, cancellationToken))
        {
            case Authority.Unavailable:
                return LearningCheck.Unavailable(asOf);
            case Authority.Limited:
                return LearningCheck.Limited(asOf);
        }

        LearningEvidenceTally tally;
        try
        {
            tally = await evidence.GetTallyAsync(learning.Id, context.Hash, asOf, cancellationToken) ?? LearningEvidenceTally.Empty;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A reset that began after the mark was read may have deleted the tally meanwhile.
            if ((await readiness.GetResetStateAsync(cancellationToken)).Resetting)
            {
                return LearningCheck.Unavailable(asOf);
            }

            throw;
        }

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
            int pages = 0;
            string? token = null;
            do
            {
                if (++pages > MaxSeedPages)
                {
                    LogSeedLimited(logger, learning.Id, contextHash);
                    return legacy.UpdatedAt;
                }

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
    /// recomputes from the stored tally.
    /// </summary>
    /// <param name="learning">The learning.</param>
    /// <param name="created">
    /// True only from the commit that just created the learning: every link to it was made since, and recorded as it
    /// was, so its tallies are complete and are marked so (never replacing a doubt), in the epoch read before anything
    /// was recorded. The replay passes false: the learning may predate the tallies, so it is marked only when the
    /// learning aggregates were ready before it recorded anything (every other link was then recorded as it was made);
    /// otherwise it has no mark and stays unverified until the rebuild reaches it.
    /// </param>
    /// <param name="cancellationToken">Cancels the refresh.</param>
    /// <returns>The states (saved when the learning's tallies are complete), or the first failure.</returns>
    public async Task<QxResult<ImmutableArray<LearningContextState>>> RefreshProposedAsync(Learning learning, bool created, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);

        // Read before anything is recorded: a reset that clears after this read moves the epoch on, so a mark written
        // with it, over tallies the clearing took, vouches for nothing.
        long epoch = await readiness.GetEpochAsync(cancellationToken);
        bool complete = created || await readiness.IsReadyAsync(AggregateFamily.LearningEvidence, cancellationToken);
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

        if (complete)
        {
            await evidence.MarkConsistentAsync(learning.Id, DateTimeOffset.MinValue, epoch, cancellationToken);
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

    [LoggerMessage(EventId = 3027, Level = LogLevel.Warning, Message = "Learning {LearningId} in context {ContextHash} was adopted before adoption dates were kept and has too much evidence to date it; its last saved time stands in.")]
    private static partial void LogSeedLimited(ILogger logger, QxId learningId, string contextHash);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Data integrity alert: learning {LearningId} has inconsistent evidence in context {ContextHash} (retrospective {RetrospectiveId}).")]
    private static partial void LogIntegrityAlert(ILogger logger, QxId learningId, string contextHash, QxId retrospectiveId);
}
