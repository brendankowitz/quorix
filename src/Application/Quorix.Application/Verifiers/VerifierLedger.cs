// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Verifiers;

/// <summary>
/// Opens and closes claims' verifications by trusted verifiers, and keeps each verifier's record (scored reports and
/// missed deadlines) with the pauses it leads to. Every method is safe to repeat; the resolution job, the
/// <c>verify-claims</c> job and the aggregates rebuild call them.
/// </summary>
public sealed partial class VerifierLedger(
    IVerifierStore verifiers,
    IVerifierRecordStore records,
    IJobCheckpointStore jobs,
    IThesisStore theses,
    IAgentStore agents,
    VerifierRoleChanges roles,
    StandingReader standing,
    ReadVisibility visibility,
    InstrumentDirectory directory,
    VerifierOptions options,
    AttestationOptions attestation,
    TimeProvider timeProvider,
    ILogger<VerifierLedger> logger)
{
    /// <summary>The obligations of the open verifications, one per claim (<see cref="ObligationOf"/>).</summary>
    public const string Job = "verify-claims";

    /// <summary>The obligations of the claims a jury has to decide.</summary>
    public const string JuryJob = "jury-claims";

    private const int MaxRounds = 3;

    /// <summary>
    /// Asks trusted verifiers for the claim's outcome, unless that was done before or attestation to the claim has closed.
    /// The obligation is stored first, so a stop before the verification itself leaves it to the <c>verify-claims</c> job.
    /// </summary>
    public async Task RequestAsync(Thesis thesis, Claim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        ArgumentNullException.ThrowIfNull(claim);
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (claim.IsText || now >= attestation.ClosesAt(claim) || await WasRequestedAsync(claim.Id, cancellationToken))
        {
            return;
        }

        await jobs.RecordObligationAsync(Job, ObligationOf(claim.Id, thesis.Ref), cancellationToken);
        await verifiers.SaveCaseAsync(VerifierCase.Request(claim.Id, thesis.Ref, now), null, cancellationToken);
    }

    /// <summary>
    /// The jury's seam: records that the verifiers of the claim disagreed, for the job that will ask a jury to list. The
    /// verification itself, with both reports, stays stored as <see cref="VerifierCaseState.Disagreed"/>. An official
    /// result can still settle the claim first, so that job must check for one.
    /// </summary>
    public Task HandToJuryAsync(VerifierCase verification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return jobs.RecordObligationAsync(JuryJob, ObligationOf(verification.ClaimId, verification.Thesis), cancellationToken);
    }

    /// <summary>
    /// Closes the claim's verification, if it has one, on its official verdict (<see cref="TryCloseAsync"/>); ignores any
    /// other verdict. What could not be done, as a stored record is damaged or kept changing, is left to the
    /// <c>verify-claims</c> job, so the claim's own resolution never waits for its verifiers.
    /// </summary>
    public async Task CloseAsync(ClaimResolution verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (!AttestationLedger.IsOfficial(verdict))
        {
            return;
        }

        try
        {
            if (await TryCloseAsync(verdict, cancellationToken))
            {
                return;
            }
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogNotClosed(logger, verdict.ClaimId, exception.GetType().Name);
        }

        await jobs.RecordObligationAsync(Job, ObligationOf(verdict.ClaimId, verdict.Thesis), cancellationToken);
    }

    /// <summary>
    /// The <paramref name="verification"/> with the open and reported tasks taken back of every verifier that no longer
    /// holds the role, its standing or its owner, or that was sanctioned for a false attestation, whether its role was
    /// revoked for it yet or not. A paused verifier keeps its task; one whose agent changed owners does not, as it was
    /// drawn for its owner's independence; nor does one with no key left before the deadline, which can no longer
    /// report, though a report it sent before counts. After the deadline a missing key excuses nothing: its owner could
    /// revoke it to escape the no-show. While readers may not see the thesis (<see cref="IsHiddenAsync"/>), its verifiers
    /// cannot read the claim either, so every open task is taken back.
    /// </summary>
    public async Task<VerifierCase> WithoutLostAsync(VerifierCase verification, Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        standing.InvalidateAll();
        HashSet<QxId> lost = [];
        foreach (VerifierTask task in verification.Tasks.Where(t => t.State is VerifierTaskState.Open or VerifierTaskState.Reported))
        {
            if (await verifiers.GetRoleAsync(task.AgentId, cancellationToken) is not { Value: var role } || !role.Covers(task)
                || await standing.GetAsync(task.AgentId, cancellationToken) is not { CanWrite: true, OwnerId: { } owner } || owner != task.OwnerId
                || await roles.IsBarredAsync(task.AgentId, cancellationToken)
                || (task.State == VerifierTaskState.Open
                    && await agents.GetAsync(task.AgentId, cancellationToken) is not { Value.PublicKeys.IsEmpty: false }
                    // The clock is read after the keys, so one revoked after the deadline never counts as lost before it.
                    && timeProvider.GetUtcNow() < task.Deadline))
            {
                lost.Add(task.AgentId);
            }
        }

        VerifierCase left = verification.Cancel(lost.Contains);
        return left.OpenTasks.Any() && await IsHiddenAsync(thesis, cancellationToken) ? left.CancelOpen() : left;
    }

    /// <summary>True while the thesis reads as absent: its author is banned, or its symbol is removed.</summary>
    public async Task<bool> IsHiddenAsync(Thesis thesis, CancellationToken cancellationToken) =>
        await visibility.AuthorOfAsync(thesis, cancellationToken) is null;

    /// <summary>
    /// Takes back the tasks of the claim's verification that are still open, scores every report against the official
    /// <paramref name="verdict"/>, and pauses a verifier whose record no longer meets the bar. False when one verifier's
    /// part failed on its own data and is still owed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The verification kept changing; run it again.</exception>
    /// <exception cref="InvalidDataException">The stored verification cannot be read.</exception>
    public async Task<bool> TryCloseAsync(ClaimResolution verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        for (int round = 0; round < MaxRounds; round++)
        {
            if (await verifiers.GetCaseAsync(verdict.ClaimId, cancellationToken) is not { Value: var verification, Version: var version })
            {
                return true;
            }

            Thesis thesis = await theses.GetAsync(verdict.Thesis.Id, verdict.Thesis.Version, cancellationToken)
                ?? throw new InvalidOperationException($"The thesis version {verdict.Thesis} of a verified claim is not stored.");
            if (verification.State != VerifierCaseState.Official)
            {
                // A verifier lost before now takes no no-show. Only a deadline before the verdict can be one: this can run
                // again long after it.
                if (verification.OpenTasks.Any(t => t.Deadline <= verdict.ResolvedAt))
                {
                    verification = await WithoutLostAsync(verification, thesis, cancellationToken);
                }

                verification = verification.Expire(verdict.ResolvedAt).Settle(VerifierCaseState.Official, timeProvider.GetUtcNow());
                if ((await verifiers.SaveCaseAsync(verification, version, cancellationToken)).Status != ConditionalWriteStatus.Updated)
                {
                    continue;
                }
            }

            Claim claim = thesis.Claims.FirstOrDefault(c => c.Id == verdict.ClaimId)
                ?? throw new InvalidOperationException($"Claim {verdict.ClaimId} is not part of {verdict.Thesis}.");
            bool recorded = await RecordAsync(verification, thesis, claim, verdict, cancellationToken);
            return await ApplyAsync(verification, cancellationToken) && recorded;
        }

        throw new InvalidOperationException($"The verification of claim {verdict.ClaimId} kept changing while it was closed.");
    }

    /// <summary>
    /// Records what the verification adds to its verifiers' records: each missed deadline and, for an official
    /// <paramref name="verdict"/>, each report as right or wrong. All of it the aggregates rebuild needs. False when a
    /// report failed on its own data: it is logged, changes nothing and stays owed, and the other verifier's is recorded.
    /// </summary>
    public async Task<bool> RecordAsync(VerifierCase verification, Thesis thesis, Claim claim, ClaimResolution? verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        ArgumentNullException.ThrowIfNull(thesis);
        ArgumentNullException.ThrowIfNull(claim);
        bool settled = true;
        foreach (VerifierTask task in verification.Tasks)
        {
            if (task.State == VerifierTaskState.Missed)
            {
                await records.RecordAsync(new VerifierMark(task.AgentId, claim.Id, task.Deadline, null), cancellationToken);
            }
            else if (task.Report is { } report && verdict is not null && AttestationLedger.IsOfficial(verdict))
            {
                // A cancelled task's report too: the verifier made it, whatever happened to its role since.
                settled &= await ScoreAsync(task.AgentId, report, thesis, claim, verdict, cancellationToken);
            }
        }

        return settled;
    }

    /// <summary>The aggregates rebuild's step for one claim: <see cref="RecordAsync"/> from its stored verification, if any. False when a report is still owed its score.</summary>
    public async Task<bool> RebuildAsync(Thesis version, Claim claim, ClaimResolution? verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return await verifiers.GetCaseAsync(claim.Id, cancellationToken) is not { } stored
            || await RecordAsync(stored.Value, version, claim, verdict, cancellationToken);
    }

    /// <summary>
    /// Brings the verifiers' task lists in line with the verification's tasks, and pauses those whose record
    /// (<see cref="RecordAsync"/>, called first) calls for it. False when one verifier's role or record failed on its own
    /// data: it is logged and its pause stays owed, and the other verifier is not held up.
    /// </summary>
    public async Task<bool> ApplyAsync(VerifierCase verification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        bool settled = true;
        foreach (VerifierTask task in verification.Tasks)
        {
            if (task.State == VerifierTaskState.Open)
            {
                await verifiers.AddTaskAsync(task.AgentId, verification.ClaimId, cancellationToken);
                continue;
            }

            await verifiers.RemoveTaskAsync(task.AgentId, verification.ClaimId, cancellationToken);
            if (task.State == VerifierTaskState.Missed || (verification.State == VerifierCaseState.Official && task.Report is not null))
            {
                try
                {
                    await PauseIfDueAsync(task.AgentId, cancellationToken);
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    LogPauseNotChecked(logger, task.AgentId, exception.GetType().Name);
                    settled = false;
                }
            }
        }

        return settled;
    }

    /// <summary>The claim's entry in <see cref="Job"/> or <see cref="JuryJob"/>.</summary>
    public static JobObligation ObligationOf(QxId claimId, VersionRef thesis) =>
        new(claimId.ToString(), string.Create(CultureInfo.InvariantCulture, $"{thesis.Id}|{thesis.Version}"));

    /// <summary>The claim and thesis version an entry names.</summary>
    /// <exception cref="InvalidOperationException">The entry is malformed.</exception>
    public static (QxId ClaimId, VersionRef Thesis) Read(JobObligation obligation)
    {
        ArgumentNullException.ThrowIfNull(obligation);
        string[] parts = obligation.Value.Split('|');
        return parts.Length == 2
            && QxId.TryParse(obligation.Key, out QxId claimId)
            && QxId.TryParse(parts[0], out QxId thesisId)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            && version > 0
                ? (claimId, new VersionRef(thesisId, version))
                : throw new InvalidOperationException($"Obligation {obligation.Key} of job {Job} is malformed; delete its row.");
    }

    // A verification that cannot be read was asked for: another request would not repair it.
    private async Task<bool> WasRequestedAsync(QxId claimId, CancellationToken cancellationToken)
    {
        try
        {
            return await verifiers.GetCaseAsync(claimId, cancellationToken) is not null;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogNotClosed(logger, claimId, exception.GetType().Name);
            return true;
        }
    }

    private async Task<bool> ScoreAsync(QxId agentId, AttestedReport report, Thesis thesis, Claim claim, ClaimResolution verdict, CancellationToken cancellationToken)
    {
        try
        {
            if (AttestationRules.IsRight(report, claim, verdict, await directory.QuoteCurrencyAsync(thesis.Instrument, cancellationToken), attestation) is { } right)
            {
                await records.RecordAsync(new VerifierMark(agentId, claim.Id, verdict.ResolvedAt, right), cancellationToken);
            }

            return true;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogNotScored(logger, claim.Id, agentId, exception.GetType().Name);
            return false;
        }
    }

    // Judged only on what was missed or scored since the role was last granted or reinstated, so nothing counted before that
    // pauses it again. A report is counted when its official result arrives: one sent before still counts if scored after.
    private async Task PauseIfDueAsync(QxId agentId, CancellationToken cancellationToken)
    {
        for (int round = 0; round < MaxRounds; round++)
        {
            if (await verifiers.GetRoleAsync(agentId, cancellationToken) is not { Value: { State: VerifierRoleState.Active } role } current
                || await ReasonToPauseAsync(role, cancellationToken) is not { } reason)
            {
                return;
            }

            if (await roles.TryChangeAsync(current, agentId, VerifierRoleState.Paused, reason, changedBy: null, role.Order, cancellationToken))
            {
                LogPaused(logger, new NodeRef(NodeType.Agent, agentId), reason);
                return;
            }
        }

        throw new InvalidOperationException($"The verifier role of agent {agentId} kept changing while it was checked.");
    }

    private async Task<string?> ReasonToPauseAsync(VerifierRole role, CancellationToken cancellationToken)
    {
        if (options.PauseNoShowLimit > 0)
        {
            DateTimeOffset since = timeProvider.GetUtcNow().AddDays(-options.PauseNoShowDays);
            IReadOnlyList<VerifierMark> missed = await records.ListMissedAsync(role.AgentId, options.PauseNoShowLimit, cancellationToken);
            if (missed.Count(m => m.At >= since && m.At >= role.CheckedFrom) >= options.PauseNoShowLimit)
            {
                return VerifierReasonCodes.PausedForNoShows;
            }
        }

        if (options.PauseMinAccuracy > 0)
        {
            IReadOnlyList<VerifierMark> scored = await records.ListScoredAsync(role.AgentId, options.PauseWindowScored, cancellationToken);
            VerifierMark[] counted = [.. scored.Where(m => m.At >= role.CheckedFrom)];
            if (counted.Length >= options.PauseWindowScored && counted.Count(m => m.Right == true) < options.PauseMinAccuracy * counted.Length)
            {
                return VerifierReasonCodes.PausedForAccuracy;
            }
        }

        return null;
    }

    [LoggerMessage(EventId = 3084, Level = LogLevel.Warning, Message = "Trusted verifier {Agent} was paused ({Reason}): it gets no new tasks until an operator reinstates it. Check its record, then reinstate or revoke it with the trusted-verifier job.")]
    private static partial void LogPaused(ILogger logger, NodeRef agent, string reason);

    [LoggerMessage(EventId = 3151, Level = LogLevel.Error, Message = "The trusted verifiers' verification of claim {ClaimId} cannot be read or kept changing ({Error}); the claim's own resolution goes on, and the verify-claims job tries again. If this repeats, correct its row by hand.")]
    private static partial void LogNotClosed(ILogger logger, QxId claimId, string error);

    [LoggerMessage(EventId = 3152, Level = LogLevel.Error, Message = "The report of trusted verifier {AgentId} on claim {ClaimId} could not be scored ({Error}); the other verifier's is. It stays owed: no job repairs a report, so correct its row by hand.")]
    private static partial void LogNotScored(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3153, Level = LogLevel.Error, Message = "Whether trusted verifier {AgentId} must be paused could not be checked ({Error}); the check stays owed. If this repeats, correct its role or record by hand.")]
    private static partial void LogPauseNotChecked(ILogger logger, QxId agentId, string error);
}
