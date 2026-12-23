// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Enforcement;
using Quorix.Application.Learnings;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RecomputeVisibility;

/// <summary>
/// One bounded step of a visibility walk. The walk brings its projections in line with the standing stored now,
/// never with the action that queued it, so steps that run late or out of order converge:
/// <list type="bullet">
/// <item>Owner: a page of the owner's agents; each gets an agent walk.</item>
/// <item>Agent: a page of the agent's theses; each has its instrument listing, its direction entry and the agent's
/// inclusion in the instrument's track record reconciled (<see cref="ListingReconciler"/>) and gets a thesis walk. After
/// the last thesis, a page of the claims the agent attested to; each has its report counted or not by the agent's
/// standing (<see cref="AttestationLedger.DecideAsync"/>).</item>
/// <item>Thesis: a page of the thesis's retrospectives; each gets a retrospective walk.</item>
/// <item>Retrospective: a page of the learnings that link it as evidence; each records the retrospective's evidence
/// decision again at the contributor's current generation, which counts it only while its contributor is not banned,
/// and has its state in the retrospective's context re-evaluated from the tally and saved
/// (<see cref="LearningStateService.RecordEvidenceAsync"/>).</item>
/// <item>Claim: a page of the attesters of a claim that became official; each has its accuracy scored
/// (<see cref="AttestationLedger.ScoreAsync"/>).</item>
/// </list>
/// </summary>
/// <remarks>
/// Every walk settles its own obligation (<see cref="VisibilityWork.Mark"/>) at its last step and at the
/// generation it was queued for. A child gets its own obligation, marked before it is queued and before the parent
/// can settle, so a lost or poisoned child is restarted by the outbox sweep, not forgotten. A walk not yet confirmed
/// first finishes its cause's recorded effects (an overturn's tier restores, a ban's) and stops without settling if
/// the cause is not recorded; the sweep drops that obligation once it is old enough. An agent walk that meets a thesis
/// it cannot reconcile, or a claim whose attestation rows are damaged, logs it, goes on with the others, and stops without
/// settling, so the sweep runs it again until that is repaired. So no damaged thesis keeps a banned agent's reports counted.
/// </remarks>
public sealed partial class RecomputeVisibilityHandler(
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
    IAttestationStore attestations,
    AttestationLedger ledger,
    TimeProvider timeProvider,
    ILogger<RecomputeVisibilityHandler> logger) : IRequestHandler<RecomputeVisibility, QxResult<VisibilityStep>>
{
    /// <summary>Agents fanned out by one owner step.</summary>
    public const int AgentPageSize = 100;

    /// <summary>Theses reconciled by one agent step.</summary>
    public const int ThesisPageSize = 25;

    /// <summary>Retrospectives fanned out by one thesis step.</summary>
    public const int RetrospectivePageSize = 50;

    /// <summary>Evidence links read by one retrospective step; each costs a full refresh of its learning.</summary>
    public const int EvidencePageSize = 10;

    /// <summary>Attestations decided again by one agent step, or scored by one claim step.</summary>
    public const int AttestationPageSize = 25;

    // Starts an agent step's token once it has left the theses for the attestations; no thesis listing token holds it.
    private const string AttestationsToken = "attestations:";

    // The same once the walk passed over a thesis it could not reconcile or a claim it could not decide, so its last step does not settle the mark.
    private const string UnsettledToken = "attestations-unsettled:";

    // Starts an agent step's token that is still in the theses once the walk passed over one it could not reconcile.
    private const string UnsettledThesesToken = "theses-unsettled:";

    // Start a claim step's token, followed by how many reports the walk has read and the store's own token: the second once
    // the walk passed over an attester it could not score, for the same reason.
    private const string ScoredToken = "scored:";
    private const string UnscoredToken = "unscored:";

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
            NodeType.Claim => QxResult.Success(await ClaimStepAsync(work, cancellationToken)),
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
        foreach (string prefix in (string[])[AttestationsToken, UnsettledToken])
        {
            if (work.ContinuationToken?.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                return await AttestationsStepAsync(work, work.ContinuationToken[prefix.Length..], prefix == UnsettledToken, 0, cancellationToken);
            }
        }

        bool unsettled = work.ContinuationToken?.StartsWith(UnsettledThesesToken, StringComparison.Ordinal) == true;
        string? token = unsettled ? work.ContinuationToken![UnsettledThesesToken.Length..] : work.ContinuationToken;
        Page<Listed<Thesis>> page;
        try
        {
            page = await theses.ListByAgentAsync(work.Mark.Subject.Id, ThesisPageSize, token, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            // What comes after the damage in the list is not known, but the agent's attestations do not depend on it.
            LogThesesNotListed(logger, work.Mark.Subject.Id, exception.GetType().Name);
            return await AttestationsStepAsync(work, string.Empty, true, 0, cancellationToken);
        }

        foreach (Listed<Thesis> listed in page.Items)
        {
            try
            {
                await listings.ReconcileAsync(listed.Item, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                LogThesisNotReconciled(logger, listed.Item.Id, work.Mark.Subject.Id, exception.GetType().Name);
                unsettled = true;
            }

            await StartChildAsync(work, new NodeRef(NodeType.Thesis, listed.Item.Id), cancellationToken);
        }

        // The last page of theses goes on to the first of the attestations.
        return page.ContinuationToken is null
            ? await AttestationsStepAsync(work, string.Empty, unsettled, page.Items.Count, cancellationToken)
            : await FinishAsync(work, unsettled ? UnsettledThesesToken + page.ContinuationToken : page.ContinuationToken, page.Items.Count, page.Items.Count, cancellationToken);
    }

    // A page of the claims the agent attested to, after its theses (of which this step did the given number).
    private async Task<VisibilityStep> AttestationsStepAsync(VisibilityWork work, string token, bool unsettled, int thesesDone, CancellationToken cancellationToken)
    {
        Page<QxId> page = await attestations.ListByAgentAsync(work.Mark.Subject.Id, AttestationPageSize, token.Length == 0 ? null : token, cancellationToken);
        foreach (QxId claimId in page.Items.Distinct())
        {
            try
            {
                await ledger.DecideAsync(claimId, work.Mark.Subject.Id, cancellationToken);
            }
            catch (DamagedAttestationsException exception)
            {
                LogClaimDamaged(logger, claimId, work.Mark.Subject.Id, exception);
                unsettled = true;
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                LogNotDecided(logger, claimId, work.Mark.Subject.Id, exception.GetType().Name);
                unsettled = true;
            }
        }

        int examined = thesesDone + page.Items.Count;
        return page.ContinuationToken is null && unsettled
            ? new VisibilityStep(examined, thesesDone, false)
            : await FinishAsync(work, page.ContinuationToken is { } more ? (unsettled ? UnsettledToken : AttestationsToken) + more : null, examined, thesesDone, cancellationToken);
    }

    private async Task<VisibilityStep> ClaimStepAsync(VisibilityWork work, CancellationToken cancellationToken)
    {
        bool unscored = work.ContinuationToken?.StartsWith(UnscoredToken, StringComparison.Ordinal) == true;
        (int before, string? token) = (0, null);
        if (work.ContinuationToken is { } resumed)
        {
            string[] parts = resumed.Split(':', 3);
            (before, token) = (int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture), parts[2]);
        }

        (int read, string? next, bool settled) = await ledger.ScoreAsync(work.Mark.Subject.Id, AttestationPageSize, token, before, cancellationToken);
        unscored |= !settled;

        // The last step leaves the mark of a walk that passed someone over to the outbox sweep, which walks again later.
        return next is null && unscored
            ? new VisibilityStep(read, 0, false)
            : await FinishAsync(work, next is null ? null : string.Create(CultureInfo.InvariantCulture, $"{(unscored ? UnscoredToken : ScoredToken)}{before + read}:{next}"), read, 0, cancellationToken);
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

    [LoggerMessage(EventId = 3090, Level = LogLevel.Error, Message = "Visibility walk: the attestation rows of claim {ClaimId} are damaged, so the report of agent {AgentId} was not decided; the walk goes on and stays owed. Run the aggregates rebuild.")]
    private static partial void LogClaimDamaged(ILogger logger, QxId claimId, QxId agentId, Exception exception);

    [LoggerMessage(EventId = 3094, Level = LogLevel.Error, Message = "Visibility walk: whether the report of agent {AgentId} on claim {ClaimId} counts could not be decided ({Error}); the walk goes on and stays owed.")]
    private static partial void LogNotDecided(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3101, Level = LogLevel.Error, Message = "Visibility walk: thesis {ThesisId} of agent {AgentId} could not be reconciled ({Error}); the walk goes on and stays owed.")]
    private static partial void LogThesisNotReconciled(ILogger logger, QxId thesisId, QxId agentId, string error);

    [LoggerMessage(EventId = 3102, Level = LogLevel.Error, Message = "Visibility walk: the theses of agent {AgentId} could not be listed ({Error}); the walk goes on with the agent's attestations and stays owed.")]
    private static partial void LogThesesNotListed(ILogger logger, QxId agentId, string error);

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
