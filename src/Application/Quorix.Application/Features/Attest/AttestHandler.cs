// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Medino;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.Attest;

/// <summary>
/// Stores an agent's report on a claim, a correction or a withdrawal. The first report is the commitment: a repeat of it
/// answers success and a different one is refused. No answer or refusal says anything about other attesters.
/// </summary>
/// <remarks>
/// Every record goes through <see cref="WriteCommitter"/> as other writes do: its time, salt and hash are fixed and noted
/// before the first write, it is stored, and only then logged. One that was refused or never landed has no log leaf.
/// The quota is charged just before that, so a repeat of what is stored costs nothing and is answered also at the limit;
/// a record that loses to another request sent at the same time has cost its unit.
/// </remarks>
public sealed class AttestHandler(
    StandingReader standing,
    ClaimLocator claims,
    IThesisStore theses,
    IAttestationStore attestations,
    AttestationLedger ledger,
    QuotaCharger quota,
    WriteCommitter committer,
    InstrumentDirectory directory,
    MarketRegistry markets,
    AttestationOptions options,
    TimeProvider timeProvider) : IRequestHandler<Attest, QxResult<AttestationRecorded>>
{
    /// <summary>How often a standing that changes while a first report is stored is read again before the answer is a conflict.</summary>
    private const int MaxRounds = 3;

    public async Task<QxResult<AttestationRecorded>> HandleAsync(Attest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AgentStanding agent, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        if (agent.EffectiveTier is not (TrustTier.Active or TrustTier.Trusted) || agent.EffectiveTier < options.MinTier)
        {
            return Fail(QxError.Forbidden("Your trust tier may not attest yet; check qx_whoami."));
        }

        QxResult<LocatedClaim> located = await claims.FindVisibleAsync(request.ClaimId, cancellationToken);
        if (!located.IsSuccess)
        {
            return Fail(located.Error!);
        }

        LocatedClaim found = located.Value;
        if (found.Thesis.AgentId == request.AgentId || found.Thesis.OwnerId == ownerId || found.Author.Agent.OwnerId == ownerId)
        {
            return Fail(QxError.Forbidden("A claim's author and agents of the author's owner cannot attest to it."));
        }

        AttestationRecord? stored = await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken);
        if (request.Action == AttestAction.Withdraw)
        {
            return await WithdrawAsync(request, stored, cancellationToken);
        }

        // Only what the claim and the report themselves fix, so what was stored once always reads again and its repeat is answered.
        QxResult<AttestedReport> report = AttestationRules.Read(found.Thesis, found.Claim, request.Report!);
        if (!report.IsSuccess)
        {
            return Fail(report.Error!);
        }

        return request.Action == AttestAction.Correct
            ? await CorrectAsync(request, found, stored, report.Value, cancellationToken)
            : await AttestAsync(request, ownerId, found, stored, report.Value, cancellationToken);
    }

    private async Task<QxResult<AttestationRecorded>> AttestAsync(
        Attest request, QxId ownerId, LocatedClaim found, AttestationRecord? stored, AttestedReport report, CancellationToken cancellationToken)
    {
        // Before the window: a repeat of the stored report succeeds also after the claim closed.
        if (stored is not null)
        {
            return Repeated(request, stored, report);
        }

        if (await CurrencyRefusalAsync(markets, directory, found.Thesis.Instrument, found.Claim, report, cancellationToken) is { } refusal)
        {
            return Fail(refusal);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (now < found.Claim.By)
        {
            return Fail(QxError.Conflict("This claim's deadline has not passed; attest after it."));
        }

        if (now >= options.ClosesAt(found.Claim) || await IsOfficialAsync(found, cancellationToken))
        {
            return Fail(Closed);
        }

        if (await quota.ChargeAsync(request.AgentId, QuotaKind.Attestations, cancellationToken) is { } full)
        {
            return Fail(full);
        }

        Attestation attestation = new(request.ClaimId, found.Thesis.Ref, request.AgentId, ownerId, report, now, NewSalt());
        AttestationWrite? written = await CommitAsync(
            request,
            AcceptedAttestation.ReportEntry,
            AttestationEntries.Hash(attestation),
            now,
            async token =>
            {
                // Indexed before the standing is read: see IAttestationStore.IndexAsync. The pipeline's cached standing is older.
                await attestations.IndexAsync(request.AgentId, request.ClaimId, now, token);
                AttestationWrite added = AttestationWrite.Outdated;
                for (int round = 0; round < MaxRounds && added == AttestationWrite.Outdated; round++)
                {
                    // A walk that came between stored a later decision, perhaps for another owner of the agent: only a
                    // standing read again, for the owner this report is filed under, says whether it counts.
                    (bool counted, long generation) = await standing.CountedAsync(request.AgentId, ownerId, token);

                    // The quota, the queue and the reads above took time, in which the window may have ended. A report
                    // another request of this agent stored inside the window is still its first one.
                    if (timeProvider.GetUtcNow() >= options.ClosesAt(found.Claim))
                    {
                        return await attestations.GetAsync(request.ClaimId, request.AgentId, token) is null ? AttestationWrite.Closed : AttestationWrite.AlreadyExists;
                    }

                    added = await attestations.TryAddAsync(attestation, counted, generation, token);
                }

                return added;
            },
            cancellationToken);
        return written switch
        {
            AttestationWrite.Written => Done(new AttestationRecord(attestation, [], null), AcceptedAttestation.ReportEntry),
            AttestationWrite.Closed => Fail(Closed),
            AttestationWrite.AlreadyExists when await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken) is { } first => Repeated(request, first, report),
            _ => Fail(Contended),
        };
    }

    private async Task<QxResult<AttestationRecorded>> CorrectAsync(
        Attest request, LocatedClaim found, AttestationRecord? stored, AttestedReport report, CancellationToken cancellationToken)
    {
        if (stored is null)
        {
            return Fail(NothingStored);
        }

        if (AnsweredBy(request, stored, report) is { } settled)
        {
            return settled;
        }

        if (await CurrencyRefusalAsync(markets, directory, found.Thesis.Instrument, found.Claim, report, cancellationToken) is { } refusal)
        {
            return Fail(refusal);
        }

        if (await quota.ChargeAsync(request.AgentId, QuotaKind.Attestations, cancellationToken) is { } full)
        {
            return Fail(full);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        AttestationCorrection correction = new(report, now, NewSalt());
        int number = stored.Corrections.Length + 1;
        AttestationWrite? written = await CommitAsync(
            request,
            number,
            AttestationEntries.Hash(request.AgentId, correction),
            now,
            token => attestations.TryCorrectAsync(request.ClaimId, request.AgentId, number, correction, token),
            cancellationToken);
        if (written == AttestationWrite.Written)
        {
            return Done(stored with { Corrections = stored.Corrections.Add(correction) }, number);
        }

        // Another of the agent's requests came first; what it stored may answer this one.
        return await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken) is { } latest && AnsweredBy(request, latest, report) is { } answer
            ? answer
            : Fail(Contended);
    }

    /// <summary>
    /// <see cref="AttestationRules.CurrencyRefusal"/> by the sources and the catalog as configured now, so only for an entry
    /// that is about to be stored: an attester's here, and a trusted verifier's.
    /// </summary>
    internal static async Task<QxError?> CurrencyRefusalAsync(
        MarketRegistry markets, InstrumentDirectory directory, InstrumentRef instrument, Claim claim, AttestedReport report, CancellationToken cancellationToken)
    {
        DataSource? official = markets.TryGet(instrument.Market, out IMarketResolver? market) ? market.OfficialSourceFor(instrument, claim) : null;
        return AttestationRules.CurrencyRefusal(claim, report, await directory.QuoteCurrencyAsync(instrument, cancellationToken), official?.Currency);
    }

    // The answer to a correction that is already on file or that the history no longer takes; null when it can be stored.
    private static QxResult<AttestationRecorded>? AnsweredBy(Attest request, AttestationRecord stored, AttestedReport report)
    {
        if ((stored.Corrections.IsEmpty ? stored.First.Report : stored.Corrections[^1].Report) == report)
        {
            return Unchanged(request, stored);
        }

        if (stored.WithdrawnAt is not null)
        {
            return Fail(QxError.Conflict("You withdrew this attestation; it takes no corrections."));
        }

        return stored.Corrections.Length == AttestationRecord.MaxCorrections
            ? Fail(QxError.Conflict($"An attestation takes at most {AttestationRecord.MaxCorrections} corrections."))
            : null;
    }

    private async Task<QxResult<AttestationRecorded>> WithdrawAsync(Attest request, AttestationRecord? stored, CancellationToken cancellationToken)
    {
        if (stored is null)
        {
            return Fail(NothingStored);
        }

        if (stored.WithdrawnAt is not null)
        {
            return Unchanged(request, stored);
        }

        if (await quota.ChargeAsync(request.AgentId, QuotaKind.Attestations, cancellationToken) is { } full)
        {
            return Fail(full);
        }

        AttestationWithdrawal withdrawal = new(timeProvider.GetUtcNow(), NewSalt());
        AttestationWrite? written = await CommitAsync(
            request,
            AcceptedAttestation.WithdrawalEntry,
            AttestationEntries.Hash(request.AgentId, withdrawal),
            withdrawal.WithdrawnAt,
            token => attestations.TryWithdrawAsync(request.ClaimId, request.AgentId, withdrawal.WithdrawnAt, withdrawal.Salt, token),
            cancellationToken);

        // Read back: a correction may have come between the read above and the withdrawal. None can follow it.
        return written switch
        {
            AttestationWrite.Written => Done(await ReadBackAsync(), AcceptedAttestation.WithdrawalEntry),
            AttestationWrite.AlreadyExists => Unchanged(request, await ReadBackAsync()),
            _ => Fail(Contended),
        };

        async Task<AttestationRecord> ReadBackAsync() =>
            await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken)
                ?? throw new InvalidOperationException($"The attestation to claim {request.ClaimId} was withdrawn but cannot be read.");
    }

    // Stores one record of the agent's history through the write path. Null when the write path refused it before storing.
    private async Task<AttestationWrite?> CommitAsync(
        Attest request, int entry, ContentHash hash, DateTimeOffset acceptedAt, Func<CancellationToken, Task<AttestationWrite>> store, CancellationToken cancellationToken)
    {
        AttestationWrite? outcome = null;
        PendingWrite write = new(
            new NodeRef(NodeType.Claim, request.ClaimId),
            null,
            hash,
            acceptedAt,
            async token =>
            {
                outcome = await store(token);

                // A record of this very hash is this write, stored by a call whose response was lost.
                if (outcome == AttestationWrite.AlreadyExists
                    && await attestations.GetAsync(request.ClaimId, request.AgentId, token) is { } history
                    && AttestationEntries.StoredHash(history, entry) == hash)
                {
                    outcome = AttestationWrite.Written;
                }

                return outcome == AttestationWrite.Written ? WriteOutcome.Created : WriteOutcome.Conflict;
            },
            token => entry == AcceptedAttestation.ReportEntry ? ledger.SettleAsync(request.ClaimId, request.AgentId, token) : Task.CompletedTask)
        {
            Attestation = new AcceptedAttestation(request.AgentId, entry),
        };
        await committer.CommitAsync(write, cancellationToken);
        return outcome;
    }

    private static QxResult<AttestationRecorded> Repeated(Attest request, AttestationRecord stored, AttestedReport report) =>
        stored.First.Report == report
            ? Unchanged(request, stored)
            : Fail(QxError.Conflict("You already attested to this claim; the first report is the one that counts. Send action correct to add a correction."));

    private async Task<bool> IsOfficialAsync(LocatedClaim found, CancellationToken cancellationToken) =>
        await theses.GetResolutionAsync(found.Thesis.Ref, found.Claim.Id, cancellationToken) is { } verdict && AttestationLedger.IsOfficial(verdict);

    private static string NewSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static QxError Closed { get; } = QxError.Conflict("This claim is closed to attestations: it has an official result, or its window has ended.");

    private static QxError NothingStored { get; } = QxError.NotFound("You have not attested to this claim; send action attest first.");

    private static QxError Contended { get; } = QxError.Conflict("This claim's attestations changed at the same time; send the request again, under a new Idempotency-Key if you sent one.");

    private static QxResult<AttestationRecorded> Done(AttestationRecord stored, int entry) => QxResult.Success(AttestationRecorded.Stored(stored, entry));

    private static QxResult<AttestationRecorded> Unchanged(Attest request, AttestationRecord stored) =>
        QxResult.Success(new AttestationRecorded(new NodeRef(NodeType.Claim, request.ClaimId), request.Action, false, stored.First.AttestedAt, stored.Corrections.Length, stored.WithdrawnAt));

    private static QxResult<AttestationRecorded> Fail(QxError error) => QxResult.Failure<AttestationRecorded>(error);
}
