// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Attestations;

/// <summary>
/// Keeps what is derived from attestations in line with standings and official verdicts: which reports count, that a
/// decided claim takes no more, and each attester's accuracy. Every method is safe to repeat; the visibility walk, the
/// resolution job and the aggregates rebuild call them.
/// </summary>
public sealed partial class AttestationLedger(
    IAttestationStore attestations,
    IAttestationAccuracyStore accuracy,
    IThesisStore theses,
    IVisibilityOutbox outbox,
    IVisibilityQueue queue,
    StandingReader standing,
    InstrumentDirectory directory,
    AttestationOptions options,
    TimeProvider timeProvider,
    ILogger<AttestationLedger> logger)
{
    private const int MaxRounds = 3;

    /// <summary>
    /// Records whether the agent's report on the claim counts under its standing as stored now. The histories a standing is
    /// made of are read one after the other, so one read can mix what was there before a ban with what came after it, and be
    /// ordered above the decision of that ban's walk. So the standing is read again after each decision, which is settled
    /// only when nothing changed.
    /// </summary>
    /// <exception cref="DamagedAttestationsException">What is derived about the claim is damaged; the rebuild must repair it first.</exception>
    /// <exception cref="InvalidOperationException">The claim or the standing kept changing; run it again.</exception>
    public async Task DecideAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken)
    {
        // Before the report lands (it is indexed first), the owner it will be filed under is the agent's own.
        QxId? filedUnder = (await attestations.GetAsync(claimId, agentId, cancellationToken))?.First.OwnerId;
        (bool Counted, long Generation) decision = await standing.CountedAsync(agentId, filedUnder, cancellationToken);
        for (int round = 0; round < MaxRounds; round++)
        {
            AttesterState? stored = await attestations.DecideAsync(claimId, agentId, decision.Counted, decision.Generation, cancellationToken);

            // The report may have landed since, under an owner that is no longer the agent's: the decision then needs that
            // owner's history too, whatever generation is stored.
            filedUnder = stored?.OwnerId ?? filedUnder;
            (bool Counted, long Generation) now = await standing.CountedAsync(agentId, filedUnder, cancellationToken);

            // A later decision stored by someone else stands: its writer reads again too. The opposite one at this generation
            // means a standing was read while it changed, so another round is needed.
            if (now == decision && stored is not null && (stored.Generation > decision.Generation || stored.Counted == decision.Counted))
            {
                return;
            }

            decision = now;
        }

        throw new InvalidOperationException($"The attestation of agent {agentId} to claim {claimId} kept changing while its standing was applied.");
    }

    /// <summary>
    /// The step after a first report is stored, run by its request and again by the replay of its accepted write: decides
    /// it again (<see cref="DecideAsync"/>), as the standing it was stored with may have been read while it changed. A
    /// decision that fails on its own leaves a mark for the agent's walk instead, so the report, which is stored, is still
    /// logged and answered.
    /// </summary>
    public async Task SettleAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken)
    {
        try
        {
            await DecideAsync(claimId, agentId, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogNotSettled(logger, claimId, agentId, exception.GetType().Name);
            await outbox.MarkAsync(new NodeRef(NodeType.Agent, agentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        }
    }

    /// <summary>
    /// Closes the claim to new reports before <paramref name="verdict"/>, if official, is stored. So a report that is on its way
    /// is stored before the verdict or refused, also when nothing follows the verdict.
    /// </summary>
    /// <returns>True when the claim has reports to score (<see cref="OweScoresAsync"/>). No later report changes it.</returns>
    public async Task<bool> RefuseNewAsync(ClaimResolution verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return IsOfficial(verdict) && await attestations.CloseAsync(verdict.ClaimId, cancellationToken);
    }

    /// <summary>
    /// Closes the claim of an official verdict to new reports and, when it has any, marks and queues a walk that scores
    /// them (<see cref="ScoreAsync"/>). A report stored before the close is scored by that walk, and one after it is
    /// refused. The mark is what is owed: a walk that could not be queued is logged and left to the outbox sweep.
    /// </summary>
    public async Task CloseAsync(ClaimResolution verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (await RefuseNewAsync(verdict, cancellationToken))
        {
            await OweScoresAsync(verdict.ClaimId, cancellationToken);
        }
    }

    /// <summary>The second half of <see cref="CloseAsync"/>, for a claim already closed that has reports: marks and queues the walk that scores them.</summary>
    public async Task OweScoresAsync(QxId claimId, CancellationToken cancellationToken)
    {
        VisibilityMark mark = await outbox.MarkAsync(new NodeRef(NodeType.Claim, claimId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        try
        {
            await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogScoringNotQueued(logger, claimId, exception);
        }
    }

    /// <summary>
    /// Scores a page of the claim's attesters against its official verdict. Returns the number read, the next page's token,
    /// and whether every one is settled: an attester whose own score fails, or whose history does not read, is logged and does
    /// not stop the others, but is still owed its score. So is one whose report names a thesis version that does not hold the
    /// claim, and a page on which no report gives the claim is not settled. While the claim has no
    /// official verdict nothing is scored, no page follows, and it is not settled. Nor is the last page when the walk met
    /// fewer reports than the claim, which takes no more, was stored with: the others were lost.
    /// </summary>
    /// <param name="claimId">The claim.</param>
    /// <param name="limit">The most attesters to read.</param>
    /// <param name="continuationToken">Where the walk resumes; null for the first page.</param>
    /// <param name="readBefore">How many the walk's earlier pages read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<(int Read, string? Next, bool Settled)> ScoreAsync(QxId claimId, int limit, string? continuationToken, int readBefore, CancellationToken cancellationToken)
    {
        (int read, string? next, bool settled) = await ScorePageAsync(claimId, limit, continuationToken, cancellationToken);
        return (read, next, settled && (next is not null || await AllReadAsync(claimId, readBefore + read, cancellationToken)));
    }

    // Whether a walk that met the given number of reports met every one stored. The aggregates rebuild corrects the number.
    private async Task<bool> AllReadAsync(QxId claimId, int read, CancellationToken cancellationToken)
    {
        try
        {
            int stored = (await attestations.GetCountsAsync(claimId, cancellationToken)).Reports;
            if (read >= stored)
            {
                return true;
            }

            LogReportsLost(logger, claimId, stored, read);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogCountsUnreadable(logger, claimId, exception.GetType().Name);
        }

        return false;
    }

    private async Task<(int Read, string? Next, bool Settled)> ScorePageAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<StoredAttestation> page = await attestations.ListAsync(claimId, limit, continuationToken, cancellationToken);
        List<AttestationRecord> records = Readable(claimId, page);
        bool settled = records.Count == page.Items.Count;

        // No single report says which version holds the claim, as each can be damaged: every one named is looked at, once.
        Dictionary<VersionRef, Thesis?> versions = [];
        foreach (VersionRef named in records.Select(r => r.First.Thesis).Distinct())
        {
            versions[named] = await HoldingAsync(named, claimId, cancellationToken);
        }

        if (versions.Values.FirstOrDefault(v => v is not null) is not { } version)
        {
            // A page can be empty, or hold no report that gives the claim, with more behind it.
            records.ForEach(r => LogElsewhere(logger, claimId, r.First.AgentId));
            return (page.Items.Count, page.ContinuationToken, page.Items.Count == 0);
        }

        Claim claim = version.Claims.First(c => c.Id == claimId);
        ClaimResolution? verdict = await theses.GetResolutionAsync(version.Ref, claimId, cancellationToken);
        if (verdict is null || !IsOfficial(verdict))
        {
            // A walk is marked only once the verdict is stored, so it was lost: the scores stay owed until it is back.
            LogVerdictMissing(logger, claimId);
            return (0, null, false);
        }

        foreach (AttestationRecord record in records)
        {
            if (versions[record.First.Thesis] is null)
            {
                LogElsewhere(logger, claimId, record.First.AgentId);
                settled = false;
                continue;
            }

            settled &= await ScoreOneAsync(record, claim, verdict, version.Instrument, cancellationToken);
        }

        return (page.Items.Count, page.ContinuationToken, settled);
    }

    /// <summary>
    /// One step of the aggregates rebuild's repair of what is derived about the whole claim, which the decisions of its
    /// attesters (<see cref="RebuildAsync"/>) need first: they are refused on damaged rows. A claim without reports is
    /// repaired too, where damage would refuse the first one. For an official <paramref name="verdict"/> it also closes the
    /// claim. Call it until it gives the claim's number of reports; the store keeps where it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">Other writes to the claim kept winning; run it again.</exception>
    public async Task<AttestationRecount> RecountAsync(QxId claimId, ClaimResolution? verdict, int limit, CancellationToken cancellationToken)
    {
        if (verdict is not null && IsOfficial(verdict))
        {
            await attestations.CloseAsync(claimId, cancellationToken);
        }

        return await attestations.RecountAsync(claimId, limit, standing.CountedAsync, cancellationToken)
            ?? throw new InvalidOperationException($"The attestations of claim {claimId} kept changing while they were recounted.");
    }

    /// <summary>
    /// The aggregates rebuild's step for one page of the attesters of a claim of <paramref name="version"/>: lists the claim under each again, scores each for an
    /// official <paramref name="verdict"/>, and, unless the claim could not be repaired (<paramref name="decide"/> is false),
    /// decides each from its standing now. Returns the number read, the next page's token, and whether every one is settled:
    /// one attester's own failure, or a history that does not read, is logged and does not stop the others. A report that names
    /// another thesis version is not scored either.
    /// </summary>
    /// <exception cref="DamagedAttestationsException">The claim's derived rows are damaged, so no attester of it can be decided.</exception>
    public async Task<(int Read, string? Next, bool Settled)> RebuildAsync(Thesis version, Claim claim, ClaimResolution? verdict, bool decide, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(claim);
        bool official = verdict is not null && IsOfficial(verdict);
        Page<StoredAttestation> page = await attestations.ListAsync(claim.Id, limit, continuationToken, cancellationToken);
        List<AttestationRecord> records = Readable(claim.Id, page);
        bool settled = records.Count == page.Items.Count;
        foreach (AttestationRecord record in records)
        {
            // Under the time it was first listed with, so a listing that is there stays one row.
            await attestations.IndexAsync(record.First.AgentId, claim.Id, record.First.AttestedAt, cancellationToken);
            if (record.First.Thesis != version.Ref)
            {
                LogElsewhere(logger, claim.Id, record.First.AgentId);
                settled = false;
            }
            else if (official)
            {
                settled &= await ScoreOneAsync(record, claim, verdict!, version.Instrument, cancellationToken);
            }
        }

        foreach (AttestationRecord record in decide ? records : [])
        {
            try
            {
                await DecideAsync(claim.Id, record.First.AgentId, cancellationToken);
            }
            catch (Exception exception) when (exception is not DamagedAttestationsException && JobFailures.IsItemFailure(exception, cancellationToken))
            {
                LogNotDecided(logger, claim.Id, record.First.AgentId, exception.GetType().Name);
                settled = false;
            }
        }

        return (page.Items.Count, page.ContinuationToken, settled);
    }

    /// <summary>True for a final verdict at the official level, inconclusive included.</summary>
    public static bool IsOfficial(ClaimResolution verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return verdict.Verdict != Verdict.Pending && verdict.Verification.Level == VerificationLevel.Official;
    }

    // The version, or null when it is not stored, does not read or does not hold the claim. A storage fault is thrown.
    private async Task<Thesis?> HoldingAsync(VersionRef named, QxId claimId, CancellationToken cancellationToken)
    {
        try
        {
            return await theses.GetAsync(named.Id, named.Version, cancellationToken) is { } version && version.Claims.Any(c => c.Id == claimId) ? version : null;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            return null;
        }
    }

    // The histories of the page that read. Each other one is logged: nothing can be done for its attester until it is repaired.
    private List<AttestationRecord> Readable(QxId claimId, Page<StoredAttestation> page)
    {
        List<AttestationRecord> records = [];
        foreach (StoredAttestation stored in page.Items)
        {
            if (stored.Record is { } record)
            {
                records.Add(record);
            }
            else
            {
                LogUnreadable(logger, claimId, stored.Agent, stored.Error ?? "unknown");
            }
        }

        return records;
    }

    // The first report only, withdrawn or not: a correction never changes the score. By the tolerances as they are now, which
    // are the platform's rules and not stored with the verdict: after a change of one, the aggregates rebuild scores
    // every claim again, so all agents are measured alike, and until then older scores keep the old rule. False when this attester's own data
    // fails; a storage fault, which the next attester would meet too, is thrown.
    private async Task<bool> ScoreOneAsync(AttestationRecord record, Claim claim, ClaimResolution verdict, InstrumentRef instrument, CancellationToken cancellationToken)
    {
        try
        {
            if (AttestationRules.IsRight(record.First.Report, claim, verdict, await PriceCurrencyAsync(verdict, instrument, cancellationToken), options) is { } right)
            {
                await accuracy.ApplyAsync(record.First.AgentId, claim.Id, right, cancellationToken);
            }

            return true;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogNotScored(logger, claim.Id, record.First.AgentId, exception.GetType().Name);
            return false;
        }
    }

    // The currency of the price the verdict rests on. The ECB's is the pair's own, whatever the catalog or a listing says now.
    // It is the only official source of prices; a new one whose currency is not fixed by the instrument must store it with the verdict.
    private async Task<string> PriceCurrencyAsync(ClaimResolution verdict, InstrumentRef instrument, CancellationToken cancellationToken) =>
        DataSource.EcbFx.Supplied(verdict.Verification.Attribution) && EcbFxResolver.QuoteCurrency(instrument) is { } currency
            ? currency
            : await directory.QuoteCurrencyAsync(instrument, cancellationToken);

    [LoggerMessage(EventId = 3106, Level = LogLevel.Error, Message = "Claim {ClaimId} was stored with {Stored} attestations but the walk that scores them found {Read}: the others were lost. The walk stays owed and runs again: put their rows back, or run the aggregates rebuild, which corrects the number.")]
    private static partial void LogReportsLost(ILogger logger, QxId claimId, int stored, int read);

    [LoggerMessage(EventId = 3107, Level = LogLevel.Error, Message = "How many attestations claim {ClaimId} has cannot be read ({Error}), so whether each was scored is not known. The walk stays owed and runs again: run the aggregates rebuild, which corrects the number.")]
    private static partial void LogCountsUnreadable(ILogger logger, QxId claimId, string error);

    [LoggerMessage(EventId = 3091, Level = LogLevel.Warning, Message = "Claim {ClaimId} is closed to attestations, but the walk that scores them could not be queued; the outbox sweep queues it again.")]
    private static partial void LogScoringNotQueued(ILogger logger, QxId claimId, Exception exception);

    [LoggerMessage(EventId = 3100, Level = LogLevel.Error, Message = "Claim {ClaimId} has attestations to score but no official verdict is stored, so none is scored. The walk stays owed and runs again: put the verdict's row back.")]
    private static partial void LogVerdictMissing(ILogger logger, QxId claimId);

    [LoggerMessage(EventId = 3092, Level = LogLevel.Error, Message = "The attestation of agent {AgentId} to claim {ClaimId} could not be scored ({Error}); the other attesters are. The walk stays owed and runs again; if this repeats, run the aggregates rebuild.")]
    private static partial void LogNotScored(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3093, Level = LogLevel.Error, Message = "Aggregates rebuild: whether the attestation of agent {AgentId} to claim {ClaimId} counts could not be decided ({Error}); the other attesters are decided. Run the rebuild again.")]
    private static partial void LogNotDecided(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3099, Level = LogLevel.Warning, Message = "The attestation of agent {AgentId} to claim {ClaimId} is stored, but whether it counts could not be settled ({Error}); the agent's walk is owed and decides it.")]
    private static partial void LogNotSettled(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3095, Level = LogLevel.Error, Message = "The stored attestation of agent {AgentId} to claim {ClaimId} cannot be read ({Error}), so it is neither scored nor decided; the work goes on with the other attesters. No job repairs a report: correct its rows by hand, then run the aggregates rebuild.")]
    private static partial void LogUnreadable(ILogger logger, QxId claimId, string agentId, string error);

    [LoggerMessage(EventId = 3096, Level = LogLevel.Error, Message = "The attestation of agent {AgentId} to claim {ClaimId} names a thesis version that cannot be read or does not hold the claim, so it is not scored; the work goes on with the other attesters. No job repairs a report: correct its row by hand, then run the aggregates rebuild.")]
    private static partial void LogElsewhere(ILogger logger, QxId claimId, QxId agentId);
}
