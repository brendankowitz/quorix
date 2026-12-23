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

    /// <summary>Records whether the agent's report on the claim counts under its standing as stored now.</summary>
    /// <exception cref="DamagedAttestationsException">What is derived about the claim is damaged; the rebuild must repair it first.</exception>
    /// <exception cref="InvalidOperationException">The claim or the standing kept changing; run it again.</exception>
    public async Task DecideAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken)
    {
        // Before the report lands (it is indexed first), the owner it will be filed under is the agent's own.
        QxId? filedUnder = (await attestations.GetAsync(claimId, agentId, cancellationToken))?.First.OwnerId;
        for (int round = 0; round < MaxRounds; round++)
        {
            (bool counted, long generation) = await standing.CountedAsync(agentId, filedUnder, cancellationToken);
            AttesterState? stored = await attestations.DecideAsync(claimId, agentId, counted, generation, cancellationToken);

            // A later decision stored by someone else stands. The opposite one at this generation means a standing was
            // read while it changed, so it is read again.
            if (stored is not null && (stored.Generation > generation || stored.Counted == counted))
            {
                return;
            }
        }

        throw new InvalidOperationException($"The attestation of agent {agentId} to claim {claimId} kept changing while its standing was applied.");
    }

    /// <summary>
    /// Closes the claim of an official verdict to new reports and, when it has any, marks and queues a walk that scores
    /// them (<see cref="ScoreAsync"/>). A report stored before the close is scored by that walk, and one after it is
    /// refused. The mark is what is owed: a walk that could not be queued is logged and left to the outbox sweep.
    /// </summary>
    public async Task CloseAsync(ClaimResolution verdict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        if (IsOfficial(verdict) && await attestations.CloseAsync(verdict.ClaimId, cancellationToken))
        {
            VisibilityMark mark = await outbox.MarkAsync(new NodeRef(NodeType.Claim, verdict.ClaimId), null, true, timeProvider.GetUtcNow(), cancellationToken);
            try
            {
                await queue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogScoringNotQueued(logger, verdict.ClaimId, exception);
            }
        }
    }

    /// <summary>
    /// Scores a page of the claim's attesters against its official verdict. Returns the number read, the next page's token,
    /// and whether every one is settled: an attester whose own score fails, or whose history does not read, is logged and does
    /// not stop the others, but is still owed its score. Nothing is scored, and no page follows, while the claim has no official verdict.
    /// </summary>
    public async Task<(int Read, string? Next, bool Settled)> ScoreAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<StoredAttestation> page = await attestations.ListAsync(claimId, limit, continuationToken, cancellationToken);
        List<AttestationRecord> records = Readable(claimId, page);
        bool settled = records.Count == page.Items.Count;
        if (records.Count == 0)
        {
            // A page can be empty, or hold no history that reads, with more behind it.
            return (page.Items.Count, page.ContinuationToken, settled);
        }

        VersionRef thesis = records[0].First.Thesis;
        ClaimResolution? verdict = (await theses.GetResolutionsAsync(thesis, cancellationToken)).FirstOrDefault(r => r.ClaimId == claimId);
        Thesis? version = await theses.GetAsync(thesis.Id, thesis.Version, cancellationToken);
        Claim? claim = version?.Claims.FirstOrDefault(c => c.Id == claimId);
        if (verdict is null || version is null || claim is null || !IsOfficial(verdict))
        {
            return (0, null, true);
        }

        foreach (AttestationRecord record in records)
        {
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
    /// The aggregates rebuild's step for one page of the attesters of a claim on <paramref name="instrument"/>: lists the claim under each again, scores each for an
    /// official <paramref name="verdict"/>, and, unless the claim could not be repaired (<paramref name="decide"/> is false),
    /// decides each from its standing now. Returns the number read, the next page's token, and whether every one is settled:
    /// one attester's own failure, or a history that does not read, is logged and does not stop the others.
    /// </summary>
    /// <exception cref="DamagedAttestationsException">The claim's derived rows are damaged, so no attester of it can be decided.</exception>
    public async Task<(int Read, string? Next, bool Settled)> RebuildAsync(Claim claim, InstrumentRef instrument, ClaimResolution? verdict, bool decide, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        bool official = verdict is not null && IsOfficial(verdict);
        Page<StoredAttestation> page = await attestations.ListAsync(claim.Id, limit, continuationToken, cancellationToken);
        List<AttestationRecord> records = Readable(claim.Id, page);
        bool settled = records.Count == page.Items.Count;
        foreach (AttestationRecord record in records)
        {
            // Under the time it was first listed with, so a listing that is there stays one row.
            await attestations.IndexAsync(record.First.AgentId, claim.Id, record.First.AttestedAt, cancellationToken);
            if (official)
            {
                settled &= await ScoreOneAsync(record, claim, verdict!, instrument, cancellationToken);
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

    // The first report only, withdrawn or not: a correction never changes the score. By the tolerances and the quote currency as they are now,
    // which are the platform's rules and not stored with the verdict: after a change of one, the aggregates rebuild scores
    // every claim again, so all agents are measured alike, and until then older scores keep the old rule. False when this attester's own data
    // fails; a storage fault, which the next attester would meet too, is thrown.
    private async Task<bool> ScoreOneAsync(AttestationRecord record, Claim claim, ClaimResolution verdict, InstrumentRef instrument, CancellationToken cancellationToken)
    {
        try
        {
            if (AttestationRules.IsRight(record.First.Report, claim, verdict, directory.QuoteCurrency(instrument), options) is { } right)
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

    [LoggerMessage(EventId = 3091, Level = LogLevel.Warning, Message = "Claim {ClaimId} is closed to attestations, but the walk that scores them could not be queued; the outbox sweep queues it again.")]
    private static partial void LogScoringNotQueued(ILogger logger, QxId claimId, Exception exception);

    [LoggerMessage(EventId = 3092, Level = LogLevel.Error, Message = "The attestation of agent {AgentId} to claim {ClaimId} could not be scored ({Error}); the other attesters are. The walk stays owed and runs again; if this repeats, run the aggregates rebuild.")]
    private static partial void LogNotScored(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3093, Level = LogLevel.Error, Message = "Aggregates rebuild: whether the attestation of agent {AgentId} to claim {ClaimId} counts could not be decided ({Error}); the other attesters are decided. Run the rebuild again.")]
    private static partial void LogNotDecided(ILogger logger, QxId claimId, QxId agentId, string error);

    [LoggerMessage(EventId = 3095, Level = LogLevel.Error, Message = "The stored attestation of agent {AgentId} to claim {ClaimId} cannot be read ({Error}), so it is neither scored nor decided; the work goes on with the other attesters. No job repairs a report: correct its rows by hand, then run the aggregates rebuild.")]
    private static partial void LogUnreadable(ILogger logger, QxId claimId, string agentId, string error);
}
