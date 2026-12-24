// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Learnings;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Verifiers;
using Quorix.Application.Visibility;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Runs <see cref="RebuildAggregates"/> as a resumable state machine. The saved position (<see cref="Position"/>) names
/// the phase (clear, theses, learnings), the outer list's page (its token and size, and how many of its items are done)
/// and, for an item a run stopped inside, the step within it (a thesis's version, and in it the claim and the page of its
/// attesters; a learning's next retrospective, edge page or context page). Every storage list page, empty ones, the
/// clearing's and the steps of a claim's recount included, is charged to the page
/// bound, and every unit of item work to the item bound; the bounds are checked before each page, before each unit
/// and at each phase change, and a run that stops saves where the next one starts.
/// </summary>
public sealed partial class RebuildAggregatesHandler(
    IMaintenanceStore maintenance,
    IThesisStore theses,
    ILearningStore learnings,
    IEdgeStore edges,
    IContentStore content,
    ILearningEvidenceStore evidence,
    ResolutionRecorder recorder,
    AttestationLedger attestations,
    VerifierLedger verifiers,
    ListingReconciler listings,
    LearningStateService states,
    IJobCheckpointStore checkpoints,
    TimeProvider timeProvider,
    ILogger<RebuildAggregatesHandler> logger,
    RebuildLimits? limits = null)
    : IRequestHandler<RebuildAggregates, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "aggregates-rebuild";

    /// <summary>
    /// The most units of item work one run does before it saves its position and stops: one per thesis version, per
    /// attester or tally recounted, per attester listed, per linked retrospective's decision and per context state refreshed.
    /// </summary>
    public const int MaxItemsPerRun = 2_000;

    /// <summary>
    /// The most storage list pages one run reads, empty ones included (a store may answer with an empty page that
    /// carries a token) and the clearing's too, so a run's storage calls stay bounded however sparse the lists are.
    /// </summary>
    public const int MaxPagesPerRun = 500;

    /// <summary>
    /// The most steps of claims' recounts one run does. They have a bound of their own because every claim that is due
    /// takes one, also when nobody reported on it, which only a few point reads and one range read find out.
    /// </summary>
    public const int MaxRecountsPerRun = 5_000;

    /// <summary>The refusal when publishing is not paused.</summary>
    public static QxError NotPaused { get; } = QxError.Conflict(
        "The aggregates rebuild is not safe under live traffic: pause publishing first (job publishing-pause), then run it again.");

    /// <summary>The answer of a run that stopped because publishing was resumed while it worked.</summary>
    public static QxError Resumed { get; } = QxError.Conflict(
        "Publishing was resumed, so the aggregates rebuild stopped and the totals are incomplete. Pause publishing again (job publishing-pause), wait until the accepted and visibility queues are empty, and run the rebuild until it finishes: it starts over from the beginning.");

    /// <summary>The refusal while another execution holds the rebuild lease.</summary>
    public static QxError Running { get; } = QxError.Conflict(
        "Another aggregates rebuild or a resolve-claims run holds the maintenance lease, or one stopped within the last 35 minutes: run one at a time. A lease left by an execution that stopped expires 5 minutes after its job's timeout.");

    private const int PageSize = 50;
    private const int LinkPageSize = 100;

    // The lookup of a context with no saved state: its first counted row, supporting then contradicting.
    private const int NoLookup = 0;
    private const int SupportLookup = 1;
    private const int ContradictLookup = 2;

    // The steps of a thesis's version, in order: its verdicts, then for each claim the repair of what is derived about its
    // attestations and its attesters' pages, the last of them without decisions where the repair failed.
    private const int VerdictsStep = 0;
    private const int RecountStep = 1;
    private const int AttestersStep = 2;
    private const int UndecidedStep = 3;

    // The steps of a learning, in order.
    private const int ProposedStep = 0;
    private const int SupportStep = 1;
    private const int ContradictStep = 2;
    private const int OwnContextStep = 3;
    private const int ContextsStep = 4;

    private readonly RebuildLimits _limits = limits ?? RebuildLimits.Default;

    public async Task<QxResult<JobRun>> HandleAsync(RebuildAggregates request, CancellationToken cancellationToken)
    {
        if (await maintenance.GetPublishingPauseAsync(cancellationToken) is not { } pause)
        {
            return QxResult.Failure<JobRun>(NotPaused);
        }

        // Exclusive before anything is read or changed: overlapping executions would clear and count against each other.
        Run run = new(_limits, Guid.NewGuid().ToString("N"), pause);
        if (!await maintenance.TryHoldRebuildLeaseAsync(run.Owner, timeProvider.GetUtcNow(), _limits.LeaseDuration, cancellationToken))
        {
            return QxResult.Failure<JobRun>(Running);
        }

        try
        {
            return await RunAsync(run, cancellationToken);
        }
        catch (LeaseLostException)
        {
            return QxResult.Failure<JobRun>(Running);
        }
        catch (PublishingResumedException)
        {
            LogResumed(logger);
            return QxResult.Failure<JobRun>(Resumed);
        }
        finally
        {
            // Best effort: a lease that is not released expires.
            await maintenance.ReleaseRebuildLeaseAsync(run.Owner, CancellationToken.None);
        }
    }

    private async Task<QxResult<JobRun>> RunAsync(Run run, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);
        run.Version = saved?.Version;
        Position? left = Position.Decode(saved?.Value);
        if (left is not null && left.Pause != run.Pause)
        {
            // Publishing was live since: what the earlier runs cleared and counted may have been written to meanwhile, before
            // or behind their position, so only a rebuild from the beginning is known to be right.
            LogStartsOver(logger);
            left = null;
        }

        Position at = left ?? Position.Start;

        // The totals of the executions before this one in the same rebuild; a new rebuild starts them at zero.
        run.PriorProcessed = at.Processed;
        run.PriorFailed = at.Failed;
        if (left is null)
        {
            // A new rebuild: saved before anything is cleared, so a run that stops while clearing resumes clearing.
            await SaveAsync(run, at, cancellationToken);
        }

        while (true)
        {
            if (!run.CanReadPage)
            {
                // The position (the next phase's start, at a phase change) was saved when it was reached.
                return QxResult.Success(new JobRun(run.Processed, Finished: false));
            }

            Position? next = at.Phase switch
            {
                Position.Clear => await ClearPageAsync(run, at, cancellationToken),
                Position.Theses => await OuterPageAsync(run, at, (t, size, ct) => theses.ListThesisIdsAsync(size, t, ct), RebuildThesisAsync, LogThesisFailed, cancellationToken),
                _ => await OuterPageAsync(run, at, (t, size, ct) => learnings.ListLearningIdsAsync(size, t, ct), RebuildLearningAsync, LogLearningFailed, cancellationToken),
            };
            if (next is null)
            {
                return QxResult.Success(new JobRun(run.Processed, Finished: false));
            }

            if (next == Position.Finished)
            {
                // Done: the next run is a new rebuild. Publishing stays paused until the operator resumes it.
                await HoldLeaseAsync(run, cancellationToken);
                await checkpoints.SaveAsync(Job, null, run.Version, cancellationToken);
                LogFinished(logger, run.PriorProcessed + run.Processed, run.PriorFailed + run.Failed);
                return QxResult.Success(new JobRun(run.Processed, Finished: true));
            }

            at = next;
        }
    }

    // One clearing page; the position after it, saved.
    private async Task<Position> ClearPageAsync(Run run, Position at, CancellationToken cancellationToken)
    {
        await PageAsync(run, cancellationToken);
        AggregateClearing page = await maintenance.ClearAggregatesAsync(_limits.ClearPageSize, at.Outer, cancellationToken);
        run.Cleared += page.Deleted;
        Position next = page.ContinuationToken is { } more ? at with { Outer = more } : Position.PhaseStart(Position.Theses);
        if (page.ContinuationToken is null)
        {
            LogCleared(logger, run.Cleared);
        }

        await SaveAsync(run, next, cancellationToken);
        return next;
    }

    // One page of the outer list (re-read with the saved token and size when resuming inside it), its items from the
    // first not done; the position after it, saved, or null when the run stopped (its position saved).
    private async Task<Position?> OuterPageAsync(
        Run run,
        Position at,
        Func<string?, int, CancellationToken, Task<Page<QxId>>> list,
        Func<Run, QxId, Position, CancellationToken, Task<Position?>> rebuild,
        Action<ILogger, QxId, string> logFailed,
        CancellationToken cancellationToken)
    {
        int size = at.Size > 0 ? at.Size : Math.Min(PageSize, run.ItemsLeft);
        at = at with { Size = size };
        await PageAsync(run, cancellationToken);
        Page<QxId> page = await list(at.Outer, size, cancellationToken);
        for (int i = at.Skip; i < page.Items.Count; i++)
        {
            QxId id = page.Items[i];
            if (at.Item != id.ToString())
            {
                // A new item, or the list moved under a stopped one (nothing should while publishing is paused): it
                // starts from its first step, which is idempotent.
                at = at.StartItem(id);
            }

            if (!run.CanWork)
            {
                await SaveAsync(run, at, cancellationToken);
                return null;
            }

            Position? done;
            try
            {
                done = await rebuild(run, id, at, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                logFailed(logger, id, exception.GetType().Name);
                done = at with { Bad = true };
            }

            if (done is null)
            {
                // Stopped inside the item: its step was saved.
                return null;
            }

            run.Processed++;
            run.Failed += done.Bad ? 1 : 0;
            at = done.EndItem(i + 1);
        }

        Position next = page.ContinuationToken is { } more
            ? Position.PhaseStart(at.Phase) with { Outer = more }
            : at.Phase == Position.Theses ? Position.PhaseStart(Position.Learnings) : Position.Finished;
        if (next != Position.Finished)
        {
            await SaveAsync(run, next, cancellationToken);
        }

        return next;
    }

    // The thesis's verdicts, version by version, then its latest version's listing. The position when it is done (Bad
    // when the reconciliation did not settle), or null when the run stopped inside it (saved).
    private async Task<Position?> RebuildThesisAsync(Run run, QxId thesisId, Position at, CancellationToken cancellationToken)
    {
        // Listed by its head, so its latest version must be there: which others it has is not known without it.
        Thesis latest = await theses.GetAsync(thesisId, null, cancellationToken)
            ?? throw new InvalidDataException("The thesis is listed, but its latest version is not stored.");

        for (int v = Math.Max(at.Index, 1); v <= latest.Version; v++)
        {
            at = at with { Index = v };
            if (at.Step == VerdictsStep)
            {
                if (!run.CanWork)
                {
                    await SaveAsync(run, at, cancellationToken);
                    return null;
                }

                await WorkAsync(run, cancellationToken);
            }

            Thesis version;
            try
            {
                version = await theses.GetAsync(thesisId, v, cancellationToken)
                    ?? throw new InvalidDataException("The thesis has later versions, but this one is not stored.");
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                // Contained to this version: its claims are not known, so none of its verdicts is counted, their derived rows
                // stay as they were and the scores of their attesters stay cleared until a rebuild reads it.
                LogVersionFailed(logger, v, thesisId, exception.GetType().Name);
                at = at with { Step = VerdictsStep, InnerSkip = 0, Inner = null, Bad = true };
                continue;
            }

            // Read and counted again when a run resumes inside the version, which changes nothing that was counted, and one by
            // one: a verdict that does not read, or cannot be counted, is contained to its claim, whose attesters are then
            // decided but not scored, also by the runs after the one that first failed.
            Dictionary<QxId, ClaimResolution?> verdicts = [];
            foreach (Claim claim in version.Claims)
            {
                verdicts[claim.Id] = null;
                try
                {
                    if (await theses.GetResolutionAsync(version.Ref, claim.Id, cancellationToken) is { } verdict)
                    {
                        // Also in a version whose work an earlier run was charged for, where nothing else is checked before this.
                        await HoldLeaseAsync(run, cancellationToken);
                        await recorder.ApplyCountsAsync(verdict, cancellationToken);
                        verdicts[claim.Id] = verdict;
                    }
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    LogVerdictFailed(logger, claim.Id, v, thesisId, exception.GetType().Name);
                    at = at with { Bad = true };
                }
            }

            if (at.Step == VerdictsStep)
            {
                at = at with { Step = RecountStep, InnerSkip = 0, Inner = null };
            }

            if (await RebuildAttestationsAsync(run, at, version, verdicts, cancellationToken) is not { } next)
            {
                return null;
            }

            at = next;
        }

        await HoldLeaseAsync(run, cancellationToken);
        if (!await listings.ReconcileAsync(latest, cancellationToken))
        {
            // The author's standing kept changing, or a store kept refusing its decision as stale: a walk was marked to
            // settle it.
            LogReconcileUnsettled(logger, thesisId);
            return at with { Bad = true };
        }

        return at;
    }

    // The attestations to the claims of version at.Index, claim by claim (at.InnerSkip of them done): each claim's derived
    // rows are repaired, step by step, and then its attesters are gone through a page at a time (at.Inner). The position
    // at the next version's start when the version is done, or null when the run stopped inside it (saved). Only claims past
    // their deadline have any. Every step of a recount is charged as a recount, every step that found a report and every page
    // as a page, and every attester in it as an item, so each holds no more than the run may still do.
    private async Task<Position?> RebuildAttestationsAsync(Run run, Position at, Thesis version, Dictionary<QxId, ClaimResolution?> verdicts, CancellationToken cancellationToken)
    {
        Position nextVersion = at with { Step = VerdictsStep, InnerSkip = 0, Inner = null };
        ImmutableArray<Claim> claims = version.Claims;
        DateTimeOffset now = timeProvider.GetUtcNow();
        while (at.InnerSkip < claims.Length)
        {
            Claim claim = claims[at.InnerSkip];
            ClaimResolution? verdict = verdicts[claim.Id];
            Position nextClaim = at with { Step = RecountStep, InnerSkip = at.InnerSkip + 1, Inner = null };
            if (claim.By > now && verdict is null)
            {
                at = nextClaim;
                continue;
            }

            bool recounts = at.Step == RecountStep;
            if (recounts ? !run.CanRecount : !run.CanReadPage)
            {
                await SaveAsync(run, at, cancellationToken);
                return null;
            }

            if (recounts)
            {
                run.Recounts++;
                await HoldLeaseAsync(run, cancellationToken);
            }
            else
            {
                await PageAsync(run, cancellationToken);
            }

            int limit = Math.Min(PageSize, run.ItemsLeft);
            int read = 0;
            try
            {
                if (recounts)
                {
                    (read, int? reports) = await attestations.RecountAsync(claim.Id, verdict, limit, cancellationToken);
                    at = reports switch
                    {
                        null => at,
                        0 => nextClaim,
                        _ => at with { Step = AttestersStep },
                    };
                    run.Pages += reports == 0 ? 0 : 1;
                }
                else
                {
                    (read, string? token, bool settled) = await attestations.RebuildAsync(version, claim, verdict, at.Step == AttestersStep, limit, at.Inner, ct => HoldLeaseAsync(run, ct), cancellationToken);
                    at = (token is null ? nextClaim : at with { Inner = token }) with { Bad = at.Bad || !settled };
                }
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                // Contained to this claim: its attesters are still listed and scored, only not decided, and the thesis's
                // other claims and versions, and their track records, go on.
                LogAttestationsFailed(logger, claim.Id, version.Id, exception.GetType().Name);
                at = (at.Step == UndecidedStep ? nextClaim : at with { Step = UndecidedStep }) with { Bad = true };
            }

            if (read > 0)
            {
                await WorkAsync(run, cancellationToken, read);
            }

            if (at.InnerSkip == nextClaim.InnerSkip)
            {
                await HoldLeaseAsync(run, cancellationToken);
                at = at with { Bad = !await RebuildVerifiersAsync(version, claim, verdict, cancellationToken) || at.Bad };
            }
        }

        return nextVersion with { Bad = at.Bad };
    }

    // The records of the claim's trusted verifiers, as the claim is left: a run that stops before the next position is saved
    // does it again. False, with the attestations and the other claims unaffected, when it did not settle.
    private async Task<bool> RebuildVerifiersAsync(Thesis version, Claim claim, ClaimResolution? verdict, CancellationToken cancellationToken)
    {
        try
        {
            return await verifiers.RebuildAsync(version, claim, verdict, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogVerifiersFailed(logger, claim.Id, version.Id, exception.GetType().Name);
            return false;
        }
    }

    // The learning's linked retrospectives (those it was proposed from, then its supporting and contradicting edges, a
    // page at a time), then its own context's state, then every other context's, a page at a time. The position when it
    // is done (Bad when a link conflicted), or null when the run stopped inside it (saved).
    private async Task<Position?> RebuildLearningAsync(Run run, QxId learningId, Position at, CancellationToken cancellationToken)
    {
        if (await learnings.GetAsync(learningId, cancellationToken) is not { } learning)
        {
            return at;
        }

        NodeRef from = new(NodeType.Learning, learningId);
        if (at.Step == ProposedStep)
        {
            // A proposal's own retrospectives are recorded by its projection even where no link edge was written.
            for (int i = at.Index; i < learning.DerivedFrom.Length; i++)
            {
                if (!run.CanWork)
                {
                    await SaveAsync(run, at with { Index = i }, cancellationToken);
                    return null;
                }

                await WorkAsync(run, cancellationToken);
                at = await RecordAsync(learning, learning.DerivedFrom[i], EdgeType.DerivedFrom, cancellationToken) ? at : at with { Bad = true };
            }

            at = at with { Step = SupportStep, Index = 0, Inner = null };
        }

        while (at.Step is SupportStep or ContradictStep)
        {
            if (!run.CanReadPage)
            {
                await SaveAsync(run, at, cancellationToken);
                return null;
            }

            EdgeType stance = at.Step == SupportStep ? EdgeType.DerivedFrom : EdgeType.ContradictedBy;
            await PageAsync(run, cancellationToken);
            Page<Edge> page = await edges.ListOutgoingAsync(from, stance, Math.Min(LinkPageSize, run.ItemsLeft), at.Inner, cancellationToken);
            foreach (Edge edge in page.Items)
            {
                await WorkAsync(run, cancellationToken);
                if (edge.To.Type == NodeType.Retrospective && !await RecordAsync(learning, edge.To.Id, stance, cancellationToken))
                {
                    at = at with { Bad = true };
                }
            }

            at = page.ContinuationToken is { } more ? at with { Inner = more } : at with { Step = at.Step + 1, Inner = null };
        }

        if (at.Step == OwnContextStep)
        {
            if (!run.CanWork)
            {
                await SaveAsync(run, at, cancellationToken);
                return null;
            }

            // Always refreshed, whether or not it has evidence yet.
            await WorkAsync(run, cancellationToken);
            Refreshed(await states.RefreshAsync(learning, learning.Context, cancellationToken));
            at = at with { Step = ContextsStep, Inner = null };
        }

        // Every other context, a page at a time; a context with no saved state is found from its first counted row, and a
        // run can stop inside that lookup.
        while (true)
        {
            if (!run.CanReadPage)
            {
                await SaveAsync(run, at, cancellationToken);
                return null;
            }

            int size = at.InnerSize > 0 ? at.InnerSize : Math.Min(LinkPageSize, run.ItemsLeft);
            at = at with { InnerSize = size };
            await PageAsync(run, cancellationToken);
            Page<string> page = await evidence.ListContextsAsync(learning.Id, size, at.Inner, cancellationToken);
            for (int k = at.InnerSkip; k < page.Items.Count; k++)
            {
                string hash = page.Items[k];
                if (at.Hash != hash)
                {
                    if (!run.CanWork)
                    {
                        await SaveAsync(run, at with { InnerSkip = k, Hash = null, Lookup = NoLookup, LookupToken = null }, cancellationToken);
                        return null;
                    }

                    await WorkAsync(run, cancellationToken);
                    at = at with { InnerSkip = k, Hash = hash, Lookup = NoLookup, LookupToken = null };
                }

                if (hash != learning.Context.Hash)
                {
                    (Context? context, at, bool stopped) = await ContextOfAsync(run, learning.Id, at, cancellationToken);
                    if (stopped)
                    {
                        await SaveAsync(run, at, cancellationToken);
                        return null;
                    }

                    if (context is not null)
                    {
                        await HoldLeaseAsync(run, cancellationToken);
                        Refreshed(await states.RefreshAsync(learning, context, cancellationToken));
                    }
                }

                at = at with { InnerSkip = k + 1, Hash = null, Lookup = NoLookup, LookupToken = null };
            }

            if (page.ContinuationToken is not { } more)
            {
                return at;
            }

            at = at with { Inner = more, InnerSize = 0, InnerSkip = 0 };
        }
    }

    // A state that could not be saved fails the learning.
    private static void Refreshed(QxResult<LearningContextState> state)
    {
        if (!state.IsSuccess)
        {
            throw new InvalidOperationException($"A learning state could not be refreshed: {state.Error!.Message}");
        }
    }

    // Records one linked retrospective's decision; false when it is linked both ways or conflicts with a stored decision
    // (not recorded; the service raised the integrity alert, event 3001). One that did not settle (the contributor's
    // standing kept changing) fails the learning, and a walk was marked to settle it.
    private async Task<bool> RecordAsync(Learning learning, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken)
    {
        if (await content.GetRetrospectiveAsync(retrospectiveId, cancellationToken) is not { } retrospective)
        {
            return true;
        }

        QxResult<Context> recorded = await states.RecordDecisionAsync(learning, retrospective, stance, cancellationToken);
        return recorded.IsSuccess || recorded.Error!.Code != QxErrorCodes.Conflict
            ? recorded.IsSuccess
            : throw new InvalidOperationException(recorded.Error.Message);
    }

    // The context of at.Hash, a tally kept for the learning: from the saved state, or else from a retrospective counted in
    // it, read a page at a time from the lookup's saved stance and token. Every page is charged and checked against the
    // page bound first; Stopped when the bound stopped the lookup, whose place is in the returned position.
    private async Task<(Context? Context, Position At, bool Stopped)> ContextOfAsync(Run run, QxId learningId, Position at, CancellationToken cancellationToken)
    {
        string hash = at.Hash!;
        if (at.Lookup == NoLookup)
        {
            if (await learnings.GetStateAsync(learningId, hash, cancellationToken) is { } state)
            {
                return (state.Value.Context, at, false);
            }

            at = at with { Lookup = SupportLookup, LookupToken = null };
        }

        while (at.Lookup is SupportLookup or ContradictLookup)
        {
            if (!run.HasPages)
            {
                return (null, at, true);
            }

            await PageAsync(run, cancellationToken);
            EdgeType stance = at.Lookup == SupportLookup ? EdgeType.DerivedFrom : EdgeType.ContradictedBy;
            Page<CountedEvidence> page = await evidence.ListCountedAsync(learningId, hash, stance, 1, at.LookupToken, cancellationToken);
            if (page.Items.Count > 0 && await content.GetRetrospectiveAsync(page.Items[0].RetrospectiveId, cancellationToken) is { } retrospective)
            {
                return (retrospective.Context, at, false);
            }

            // An empty page with a token is not the end of this stance's rows.
            at = page.Items.Count == 0 && page.ContinuationToken is { } more
                ? at with { LookupToken = more }
                : at with { Lookup = at.Lookup + 1, LookupToken = null };
        }

        return (null, at, false);
    }

    // Charges one storage page to the run and checks the lease is still this execution's before the page's work.
    private async Task PageAsync(Run run, CancellationToken cancellationToken)
    {
        run.Pages++;
        await HoldLeaseAsync(run, cancellationToken);
    }

    // Charges one unit of item work to the run and renews the lease before it, so a lease is renewed throughout the work.
    private async Task WorkAsync(Run run, CancellationToken cancellationToken, int items = 1)
    {
        run.Items += items;
        await HoldLeaseAsync(run, cancellationToken);
    }

    // Renews the lease and checks that publishing is still in the pause the run began in; an execution that lost either stops
    // at once, without saving or changing anything more.
    private async Task HoldLeaseAsync(Run run, CancellationToken cancellationToken)
    {
        if (!await maintenance.TryHoldRebuildLeaseAsync(run.Owner, timeProvider.GetUtcNow(), _limits.LeaseDuration, cancellationToken))
        {
            throw new LeaseLostException();
        }

        if (await maintenance.GetPublishingPauseAsync(cancellationToken) != run.Pause)
        {
            throw new PublishingResumedException();
        }
    }

    // Conditional on the position this run read or last saved, so two runs at once cannot both go on.
    private async Task SaveAsync(Run run, Position at, CancellationToken cancellationToken)
    {
        await HoldLeaseAsync(run, cancellationToken);
        Position totals = at with { Pause = run.Pause, Processed = run.PriorProcessed + run.Processed, Failed = run.PriorFailed + run.Failed };
        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, totals.Encode(), run.Version, cancellationToken);
        run.Version = result.Status == ConditionalWriteStatus.Updated
            ? result.Version
            : throw new LeaseLostException();
    }

    /// <summary>
    /// Where a rebuild is: <see cref="Phase"/>; the outer list page by its token (<see cref="Outer"/>, null for the
    /// first) and size (<see cref="Size"/>, 0 until read), and how many of its items are done (<see cref="Skip"/>); the
    /// item in progress (<see cref="Item"/>) and its step: <see cref="Step"/>, <see cref="Index"/> (a
    /// thesis's next version, or the next retrospective it was proposed from), <see cref="Inner"/> (the token of its edge
    /// or context list), and whether a link of it conflicted so far (<see cref="Bad"/>). In a thesis's version, <see cref="InnerSkip"/> and
    /// <see cref="Inner"/> place the claim and the page of attesters in progress. In a learning's context step,
    /// <see cref="InnerSize"/> and <see cref="InnerSkip"/> place the context page, <see cref="Hash"/> is the context in
    /// progress, and <see cref="Lookup"/> and <see cref="LookupToken"/> place the lookup of its first counted row. In the
    /// clear phase, <see cref="Outer"/> is the clearing's token. A saved position also holds the rebuild's totals so far,
    /// over every execution (<see cref="Processed"/> items and <see cref="Failed"/> not settled), which the finishing log
    /// line reports, and the publishing pause it belongs to (<see cref="Pause"/>), outside which it is void; only the save
    /// sets them.
    /// </summary>
    internal sealed record Position(
        string Phase,
        string? Outer,
        int Size,
        int Skip,
        string? Item,
        int Step,
        int Index,
        string? Inner,
        bool Bad,
        int InnerSize = 0,
        int InnerSkip = 0,
        string? Hash = null,
        int Lookup = 0,
        string? LookupToken = null,
        int Processed = 0,
        int Failed = 0,
        string? Pause = null)
    {
        public const string Clear = "clear";
        public const string Theses = "theses";
        public const string Learnings = "learnings";
        private const string Done = "done";

        public static Position Start { get; } = PhaseStart(Clear);

        public static Position Finished { get; } = PhaseStart(Done);

        public static Position PhaseStart(string phase) => new(phase, null, 0, 0, null, 0, 0, null, false);

        public Position StartItem(QxId id) => ResetItem() with { Item = id.ToString() };

        public Position EndItem(int skip) => ResetItem() with { Skip = skip, Item = null };

        private Position ResetItem() =>
            this with { Step = 0, Index = 0, Inner = null, Bad = false, InnerSize = 0, InnerSkip = 0, Hash = null, Lookup = 0, LookupToken = null };

        public string Encode() => JsonSerializer.Serialize(this);

        // The saved position; null for a new rebuild (nothing saved, the last one finished, or a form this build does
        // not read).
        public static Position? Decode(string? saved)
        {
            if (string.IsNullOrEmpty(saved))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<Position>(saved) is { Phase: Clear or Theses or Learnings, Size: >= 0, Skip: >= 0, Step: >= 0 and <= ContextsStep, Index: >= 0, InnerSize: >= 0, InnerSkip: >= 0, Lookup: >= NoLookup and <= ContradictLookup + 1, Processed: >= 0, Failed: >= 0 } position
                    ? position
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    // What this run has done, against its bounds, and the version of the position it last saved.
    private sealed class Run(RebuildLimits limits, string owner, string pause)
    {
        // This execution's lease owner id.
        public string Owner { get; } = owner;

        // The publishing pause this execution began in.
        public string Pause { get; } = pause;

        public VersionToken? Version { get; set; }

        public int Processed { get; set; }

        public int Items { get; set; }

        public int Pages { get; set; }

        public int Recounts { get; set; }

        public int Failed { get; set; }

        // The rebuild's totals saved by the executions before this one.
        public int PriorProcessed { get; set; }

        public int PriorFailed { get; set; }

        public int Cleared { get; set; }

        public int ItemsLeft => Math.Max(limits.MaxItems - Items, 0);

        public bool CanWork => Items < limits.MaxItems;

        // Whether a step costs a page is known only after it, so it may go one page past the bound, and then no other starts.
        public bool CanRecount => CanWork && Recounts < limits.MaxRecounts && Pages <= limits.MaxPages;

        public bool HasPages => Pages < limits.MaxPages;

        public bool CanReadPage => CanWork && HasPages;
    }

    // The lease was taken by another execution (this one's expired) or the saved position moved under this run.
    private sealed class LeaseLostException : Exception
    {
        public LeaseLostException()
            : base("Another aggregates rebuild holds the lease or moved the saved position; run one at a time.")
        {
        }
    }

    // Publishing is no longer in the pause this run began in.
    private sealed class PublishingResumedException : Exception
    {
        public PublishingResumedException()
            : base("Publishing was resumed while the aggregates rebuild ran.")
        {
        }
    }

    // An item's failure is logged by its type alone: a message may quote what an agent wrote, withheld text included.
    [LoggerMessage(EventId = 3023, Level = LogLevel.Error, Message = "Aggregates rebuild: thesis {ThesisId} failed on its own data ({Error}); skipped, the rebuild goes on.")]
    private static partial void LogThesisFailed(ILogger logger, QxId thesisId, string error);

    [LoggerMessage(EventId = 3024, Level = LogLevel.Error, Message = "Aggregates rebuild: learning {LearningId} failed on its own data ({Error}); skipped, the rebuild goes on.")]
    private static partial void LogLearningFailed(ILogger logger, QxId learningId, string error);

    [LoggerMessage(EventId = 3034, Level = LogLevel.Warning, Message = "Aggregates rebuild: the standing of the author of thesis {ThesisId} kept changing while it was reconciled; a walk will settle it.")]
    private static partial void LogReconcileUnsettled(ILogger logger, QxId thesisId);

    [LoggerMessage(EventId = 3150, Level = LogLevel.Error, Message = "Aggregates rebuild: the verification of claim {ClaimId} of thesis {ThesisId} by trusted verifiers cannot be read ({Error}), so their records lack it; the rebuild goes on. Correct its row by hand, then run the rebuild again.")]
    private static partial void LogVerifiersFailed(ILogger logger, QxId claimId, QxId thesisId, string error);

    [LoggerMessage(EventId = 3089, Level = LogLevel.Error, Message = "Aggregates rebuild: the attestations of claim {ClaimId} of thesis {ThesisId} kept changing or failed on their own data ({Error}); skipped, the rebuild goes on.")]
    private static partial void LogAttestationsFailed(ILogger logger, QxId claimId, QxId thesisId, string error);

    [LoggerMessage(EventId = 3098, Level = LogLevel.Error, Message = "Aggregates rebuild: version {Version} of thesis {ThesisId} is not stored or does not read ({Error}), so its verdicts are not counted and the attestations to its claims are not repaired; skipped, the rebuild goes on.")]
    private static partial void LogVersionFailed(ILogger logger, int version, QxId thesisId, string error);

    [LoggerMessage(EventId = 3088, Level = LogLevel.Error, Message = "Aggregates rebuild: the verdict on claim {ClaimId} of version {Version} of thesis {ThesisId} does not read or could not be counted ({Error}), so the claim is missing from the track records and from its attesters' accuracy; the thesis's other claims and versions go on. Correct its row by hand, then run the rebuild again.")]
    private static partial void LogVerdictFailed(ILogger logger, QxId claimId, int version, QxId thesisId, string error);

    [LoggerMessage(EventId = 3036, Level = LogLevel.Information, Message = "Aggregates rebuild: cleared {Cleared} aggregate rows; recomputing from the source rows.")]
    private static partial void LogCleared(ILogger logger, int cleared);

    [LoggerMessage(EventId = 3162, Level = LogLevel.Warning, Message = "Aggregates rebuild: publishing was resumed, so the rebuild stopped and the totals are incomplete. Pause publishing again, wait until the accepted and visibility queues are empty, and run the rebuild until it finishes; it starts over from the beginning.")]
    private static partial void LogResumed(ILogger logger);

    [LoggerMessage(EventId = 3161, Level = LogLevel.Warning, Message = "Aggregates rebuild: publishing was resumed since the last run, so the saved position is no longer safe; the rebuild starts over from the beginning.")]
    private static partial void LogStartsOver(ILogger logger);

    [LoggerMessage(EventId = 3037, Level = LogLevel.Warning, Message = "Aggregates rebuild finished: {Processed} theses and learnings, {Failed} not settled (logged above, across every execution of this rebuild). Publishing is still paused; resume it with job publishing-resume.")]
    private static partial void LogFinished(ILogger logger, int processed, int failed);
}
