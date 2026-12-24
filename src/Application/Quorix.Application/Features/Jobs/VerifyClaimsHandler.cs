// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Features.ReviewTrustTier;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Verifiers;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Moves every open verification on by what happened since the last run. The obligations of
/// <see cref="VerifierLedger.Job"/> list them; a run looks at <see cref="MaxPerRun"/> from a saved position that wraps.
/// </summary>
/// <remarks>
/// A verification is one row, so each step is one conditional write: a report, a missed deadline and a replacement never
/// mix. Its effects follow (the verifiers' records and task lists, the verdict, the jury's entry), all repeated by the
/// next run until they are done, and the obligation is settled last. A run holds the maintenance lease that
/// <see cref="ResolveDueClaimsHandler"/> and the aggregates rebuild take, for longer than the job's time-out, so it never
/// needs to renew it.
/// </remarks>
public sealed partial class VerifyClaimsHandler(
    IVerifierStore verifiers,
    IJobCheckpointStore checkpoints,
    IMaintenanceStore maintenance,
    IThesisStore theses,
    VerifierLedger ledger,
    VerifierRoleChanges roles,
    VerifierDraw draw,
    ResolutionRecorder recorder,
    StandingReader standing,
    IMediator mediator,
    VerifierOptions options,
    AttestationOptions attestation,
    TimeProvider timeProvider,
    ILogger<VerifyClaimsHandler> logger) : IRequestHandler<VerifyClaims, QxResult<JobRun>>
{
    /// <summary>The most verifications one run looks at; the next run continues.</summary>
    public const int MaxPerRun = 500;

    private const int RolePageSize = 50;

    // The position is saved between pages, so they are small: one that the time-out stops would be read again for ever.
    private const int PageSize = 10;
    private const int MaxPagesPerRun = 100;
    private const int MaxRounds = 3;

    /// <summary>
    /// How long a run starts new pages: well within infra/main.bicep's time-out for the job, so the last page can finish.
    /// </summary>
    public static readonly TimeSpan WorkTime = TimeSpan.FromMinutes(5);

    /// <summary>How long a run holds the maintenance lease: longer than that time-out, as nothing renews it.</summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(15);

    // Just under a day, so an hourly schedule draws again at the same hour.
    private static readonly TimeSpan DrawInterval = TimeSpan.FromHours(23);

    public async Task<QxResult<JobRun>> HandleAsync(VerifyClaims request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string owner = Guid.NewGuid().ToString("N");
        DateTimeOffset started = timeProvider.GetUtcNow();
        if (!await maintenance.TryHoldRebuildLeaseAsync(owner, started, LeaseDuration, cancellationToken))
        {
            LogSkipped(logger);
            return QxResult.Success(new JobRun(0, Finished: false));
        }

        try
        {
            return QxResult.Success(await RunAsync(started, cancellationToken));
        }
        finally
        {
            // Best effort: a lease that is not released expires.
            await maintenance.ReleaseRebuildLeaseAsync(owner, CancellationToken.None);
        }
    }

    private async Task<JobRun> RunAsync(DateTimeOffset started, CancellationToken cancellationToken)
    {
        if (await maintenance.IsPublishingPausedAsync(cancellationToken))
        {
            LogSkipped(logger);
            return new JobRun(0, Finished: false);
        }

        IReadOnlyList<QxId> active = await ReadRolesAsync(cancellationToken);
        Versioned<string?>? saved = await checkpoints.GetAsync(VerifierLedger.Job, cancellationToken);
        string? token = saved?.Value;
        int processed = 0;
        int pages = 0;
        bool stopped = false;
        try
        {
            do
            {
                pages++;
                Page<Versioned<JobObligation>> page = await checkpoints.ListObligationsAsync(VerifierLedger.Job, PageSize, token, cancellationToken);
                foreach (Versioned<JobObligation> obligation in page.Items)
                {
                    // Read afresh before every claim: a pause set during the run stops it before the next verdict.
                    if (await maintenance.IsPublishingPausedAsync(cancellationToken))
                    {
                        LogSkipped(logger);
                        stopped = true;
                        break;
                    }

                    await ProcessAsync(obligation, active, cancellationToken);
                    processed++;
                }

                token = stopped ? token : page.ContinuationToken;
            }
            while (!stopped && token is not null && processed < MaxPerRun && pages < MaxPagesPerRun && timeProvider.GetUtcNow() - started < WorkTime);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, VerifierLedger.Job, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(VerifierLedger.Job, token, saved?.Version, cancellationToken);
        return new JobRun(processed, !stopped && token is null && result.Status == ConditionalWriteStatus.Updated);
    }

    // The agents that may be drawn. An operator grants each role by hand, so there are few and all are read; the ledger
    // entry of each one's latest change is written again on the way, for a change that stopped before it. An agent whose
    // entry cannot be written is not drawn, as the public record does not show its role; the other claims go on. One
    // sanctioned for a false attestation since it got the role loses it here, before any of its reports can settle a claim.
    private async Task<IReadOnlyList<QxId>> ReadRolesAsync(CancellationToken cancellationToken)
    {
        List<QxId> active = [];
        string? token = null;
        do
        {
            Page<QxId> page = await verifiers.ListRolesAsync(RolePageSize, token, cancellationToken);
            foreach (QxId agentId in page.Items)
            {
                Versioned<VerifierRole>? role;
                try
                {
                    // Read one by one, so a damaged row holds up no other verifier.
                    role = await verifiers.GetRoleAsync(agentId, cancellationToken);
                    if (role is null)
                    {
                        continue;
                    }

                    await roles.RecordAsync(role.Value, cancellationToken);
                    if (role.Value.IsHeld && await roles.IsBarredAsync(agentId, cancellationToken))
                    {
                        await roles.TryChangeAsync(role, agentId, VerifierRoleState.Revoked, VerifierReasonCodes.Revoked, null, role.Value.Order, cancellationToken);
                        continue;
                    }
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    LogRoleFailed(logger, agentId, exception.GetType().Name);
                    continue;
                }

                if (role.Value.State == VerifierRoleState.Active)
                {
                    active.Add(agentId);
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return active;
    }

    private async Task ProcessAsync(Versioned<JobObligation> obligation, IReadOnlyList<QxId> active, CancellationToken cancellationToken)
    {
        try
        {
            (QxId claimId, VersionRef thesis) = VerifierLedger.Read(obligation.Value);
            if (await AdvanceAsync(claimId, thesis, active, cancellationToken))
            {
                await checkpoints.SettleObligationAsync(VerifierLedger.Job, obligation.Value.Key, obligation.Version, cancellationToken);
            }
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogItemFailed(logger, obligation.Value.Key, exception.GetType().Name);
        }
    }

    // Moves one verification on and applies its effects; true when nothing about it is owed any more.
    private async Task<bool> AdvanceAsync(QxId claimId, VersionRef thesisRef, IReadOnlyList<QxId> active, CancellationToken cancellationToken)
    {
        Thesis thesis = await theses.GetAsync(thesisRef.Id, thesisRef.Version, cancellationToken)
            ?? throw new InvalidOperationException($"The thesis version {thesisRef} of a claim to verify is not stored.");
        Claim claim = thesis.Claims.FirstOrDefault(c => c.Id == claimId)
            ?? throw new InvalidOperationException($"Claim {claimId} is not part of {thesisRef}.");

        for (int round = 0; round < MaxRounds; round++)
        {
            // Read again every round and before anything else: an official result ends the verification wherever it stands.
            ClaimResolution? verdict = await theses.GetResolutionAsync(thesisRef, claimId, cancellationToken);
            if (verdict is not null && AttestationLedger.IsOfficial(verdict))
            {
                return await ledger.TryCloseAsync(verdict, cancellationToken);
            }

            Versioned<VerifierCase>? stored = await verifiers.GetCaseAsync(claimId, cancellationToken);
            VerifierCase before = stored?.Value ?? VerifierCase.Request(claimId, thesisRef, timeProvider.GetUtcNow());
            standing.InvalidateAll();
            VerifierCase current = verdict is null ? await ReopenIfLostAsync(before, thesis, cancellationToken) : before;
            VerifierCase after = current.State == VerifierCaseState.Open ? await StepAsync(current, thesis, claim, active, cancellationToken) : current;
            if ((stored is null || after != before)
                && (await verifiers.SaveCaseAsync(after, stored?.Version, cancellationToken)).Status != ConditionalWriteStatus.Updated)
            {
                continue;
            }

            // One verifier's own fault stays owed and does not keep the claim from its outcome.
            bool settled = await ledger.RecordAsync(after, thesis, claim, null, cancellationToken);
            settled &= await ledger.ApplyAsync(after, cancellationToken);
            return await FinishAsync(after, thesis, cancellationToken) && settled;
        }

        throw new InvalidOperationException($"The verification of claim {claimId} kept changing while the run moved it on.");
    }

    // An agreement whose verdict a stopped run never stored: open again if one of its verifiers was lost meanwhile. Once the
    // verdict is stored, it stands.
    private async Task<VerifierCase> ReopenIfLostAsync(VerifierCase stored, Thesis thesis, CancellationToken cancellationToken)
    {
        if (stored.State != VerifierCaseState.Agreed)
        {
            return stored;
        }

        VerifierCase left = await ledger.WithoutLostAsync(stored, thesis, cancellationToken);
        return left.Tasks.SequenceEqual(stored.Tasks)
            ? stored
            : left with { State = VerifierCaseState.Open, SettledAt = null, Verdict = null, Observed = null, ObservedAt = null };
    }

    // The verification as it should stand now: verifiers lost first, so a loss before the deadline is never a no-show however
    // late the job runs (nor is a deadline missed shortly before the loss); then deadlines; then the outcome, or whoever is
    // still needed.
    private async Task<VerifierCase> StepAsync(VerifierCase stored, Thesis thesis, Claim claim, IReadOnlyList<QxId> active, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        // The array of tasks is compared by reference, so an unchanged one is kept: the row is written only when it changed.
        VerifierCase verification = (await ledger.WithoutLostAsync(stored, thesis, cancellationToken)).Expire(now);
        if (verification.Tasks.SequenceEqual(stored.Tasks))
        {
            verification = stored;
        }

        if (verification.Reports is [{ Report: { } first }, { Report: { } second }])
        {
            return VerifierAgreement.Of(first, second, claim, attestation) is { } agreed
                ? verification.Settle(VerifierCaseState.Agreed, now) with { Verdict = agreed.Verdict, Observed = agreed.Observed, ObservedAt = agreed.ObservedAt }
                : verification.Settle(VerifierCaseState.Disagreed, now);
        }

        if (verification.EmptyPlaces.IsEmpty)
        {
            return verification;
        }

        if (verification.IsExhausted || now >= attestation.ClosesAt(claim))
        {
            return verification.Settle(VerifierCaseState.Unmet, now);
        }

        // Nobody is asked about a claim that nobody may read; the draw goes on if it is shown again.
        if (now < verification.NextAssignAt || await ledger.IsHiddenAsync(thesis, cancellationToken))
        {
            return verification;
        }

        IReadOnlyList<(QxId AgentId, QxId OwnerId)> drawn = await draw.DrawAsync(active, verification, thesis, cancellationToken);
        if (drawn.Count == 0)
        {
            LogTooFew(logger, claim.Id, verification.EmptyPlaces.Length);
            return verification with { NextAssignAt = now + DrawInterval };
        }

        // Listed under each verifier before the tasks exist, so the most open tasks one may have is never overrun.
        foreach ((QxId agent, _) in drawn)
        {
            await verifiers.AddTaskAsync(agent, claim.Id, cancellationToken);
        }

        return verification with
        {
            NextAssignAt = now,
            Tasks =
            [
                .. verification.Tasks,
                .. drawn.Zip(verification.EmptyPlaces, (d, place) => new VerifierTask(
                    place, d.AgentId, d.OwnerId, now, now.AddHours(options.ReportHours), VerifierTaskState.Open, null, null, null)),
            ],
        };
    }

    private async Task<bool> FinishAsync(VerifierCase verification, Thesis thesis, CancellationToken cancellationToken)
    {
        switch (verification.State)
        {
            case VerifierCaseState.Open:
                return false;

            case VerifierCaseState.Agreed:
                // Built from the row alone, so a repeat records the same verdict.
                await recorder.RecordAsync(
                    new ClaimResolution(
                        verification.ClaimId,
                        verification.Thesis,
                        verification.Verdict!.Value,
                        verification.SettledAt!.Value,
                        null,
                        verification.Observed,
                        ClaimVerification.ByTrustedVerifiers(verification.ObservedAt!.Value)),
                    cancellationToken);
                await ReviewAuthorAsync(thesis.AgentId, cancellationToken);
                LogVerified(logger, verification.ClaimId, verification.Verdict.Value);
                return true;

            case VerifierCaseState.Disagreed:
                await ledger.HandToJuryAsync(verification, cancellationToken);
                LogDisagreed(logger, verification.ClaimId);
                return true;

            case VerifierCaseState.Unmet:
                LogUnmet(logger, verification.ClaimId);
                return true;

            default:
                // Official: closed by the resolution job, whose own row replays whatever it still owes.
                return true;
        }
    }

    private async Task ReviewAuthorAsync(QxId author, CancellationToken cancellationToken)
    {
        QxResult<TrustTierReview> review = await mediator.SendAsync(new ReviewTrustTier.ReviewTrustTier(author), cancellationToken);
        if (!review.IsSuccess)
        {
            throw new InvalidOperationException($"The trust tier of agent {author} was not reviewed ({review.Error!.Code}): {review.Error.Message}");
        }
    }

    [LoggerMessage(EventId = 3080, Level = LogLevel.Information, Message = "Claim {ClaimId} verified {Verdict} by two trusted verifiers.")]
    private static partial void LogVerified(ILogger logger, QxId claimId, Verdict verdict);

    [LoggerMessage(EventId = 3081, Level = LogLevel.Information, Message = "The trusted verifiers of claim {ClaimId} disagreed; it waits, unscored, for a jury.")]
    private static partial void LogDisagreed(ILogger logger, QxId claimId);

    [LoggerMessage(EventId = 3082, Level = LogLevel.Information, Message = "Claim {ClaimId} did not get two trusted verifiers' reports; it keeps its peer or unverified level.")]
    private static partial void LogUnmet(ILogger logger, QxId claimId);

    [LoggerMessage(EventId = 3083, Level = LogLevel.Warning, Message = "Claim {ClaimId} needs {Needed} trusted verifier(s) and too few are eligible; the draw is repeated tomorrow. Grant the role to more agents of independent owners if this goes on.")]
    private static partial void LogTooFew(ILogger logger, QxId claimId, int needed);

    [LoggerMessage(EventId = 3085, Level = LogLevel.Error, Message = "Verify claims: the verification of claim {ClaimId} failed on its own data ({Error}); left for the next run, the job goes on.")]
    private static partial void LogItemFailed(ILogger logger, string claimId, string error);

    [LoggerMessage(EventId = 3087, Level = LogLevel.Error, Message = "Verify claims: agent {AgentId}'s verifier role could not be read or its ledger entry not written ({Error}); the agent gets no new tasks until a run does both, the job goes on.")]
    private static partial void LogRoleFailed(ILogger logger, QxId agentId, string error);

    [LoggerMessage(EventId = 3086, Level = LogLevel.Information, Message = "Verify claims: publishing is paused, or another job holds the maintenance lease; the next run continues.")]
    private static partial void LogSkipped(ILogger logger);
}
