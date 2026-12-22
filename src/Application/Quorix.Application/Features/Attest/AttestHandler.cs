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

namespace Quorix.Application.Features.Attest;

/// <summary>
/// Stores an agent's report on a claim, a correction or a withdrawal. The first report is the commitment: a repeat of it
/// answers success and a different one is refused. No answer or refusal says anything about other attesters.
/// </summary>
public sealed class AttestHandler(
    StandingReader standing,
    ClaimLocator claims,
    IThesisStore theses,
    IAttestationStore attestations,
    ITransparencyLog log,
    InstrumentDirectory directory,
    AttestationOptions options,
    TimeProvider timeProvider) : IRequestHandler<Attest, QxResult<AttestationRecorded>>
{
    /// <summary>Reads of the history before a correction that keeps losing its number is refused.</summary>
    private const int MaxRounds = 2;

    public async Task<QxResult<AttestationRecorded>> HandleAsync(Attest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AgentStanding agent, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        if (agent.EffectiveTier is not (TrustTier.Active or TrustTier.Trusted) || agent.EffectiveTier < options.MinTier)
        {
            return Fail(QxError.Forbidden("Your trust tier may not attest yet; check qx_whoami."));
        }

        if (await claims.FindVisibleAsync(request.ClaimId, cancellationToken) is not { } found)
        {
            return Fail(QxError.NotFound("No visible claim has that ID; check claim_id."));
        }

        if (found.Thesis.AgentId == request.AgentId || found.Thesis.OwnerId == ownerId || found.Author.Agent.OwnerId == ownerId)
        {
            return Fail(QxError.Forbidden("A claim's author and agents of the author's owner cannot attest to it."));
        }

        AttestationRecord? stored = await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken);
        if (request.Action == AttestAction.Withdraw)
        {
            return await WithdrawAsync(request, stored, cancellationToken);
        }

        QxResult<AttestedReport> report = AttestationRules.Read(found.Thesis, found.Claim, directory.QuoteCurrency(found.Thesis.Instrument), request.Report!);
        if (!report.IsSuccess)
        {
            return Fail(report.Error!);
        }

        return request.Action == AttestAction.Correct
            ? await CorrectAsync(request, stored, report.Value, cancellationToken)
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

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (now < found.Claim.By)
        {
            return Fail(QxError.Conflict("This claim's deadline has not passed; attest after it."));
        }

        if (now >= options.ClosesAt(found.Claim) || await IsOfficialAsync(found, cancellationToken))
        {
            return Fail(Closed);
        }

        // Indexed before the standing is read: see IAttestationStore.IndexAsync. The pipeline's cached standing is older.
        await attestations.IndexAsync(request.AgentId, request.ClaimId, now, cancellationToken);
        (bool counted, long generation) = await standing.CountedAsync(request.AgentId, ownerId, cancellationToken);
        Attestation attestation = new(request.ClaimId, found.Thesis.Ref, request.AgentId, ownerId, report, now, NewSalt());

        // Logged first, so no stored report lacks a leaf; a leaf whose report never landed is harmless.
        await LogAsync(request.ClaimId, attestation, now, cancellationToken);
        return await attestations.TryAddAsync(attestation, counted, generation, cancellationToken) switch
        {
            AttestationWrite.Written => Done(request, new AttestationRecord(attestation, [], null), created: true),
            AttestationWrite.Closed => Fail(Closed),
            AttestationWrite.AlreadyExists when await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken) is { } first => Repeated(request, first, report),
            _ => Fail(Contended),
        };
    }

    private async Task<QxResult<AttestationRecorded>> CorrectAsync(Attest request, AttestationRecord? stored, AttestedReport report, CancellationToken cancellationToken)
    {
        for (int round = 0; round < MaxRounds; round++)
        {
            if (stored is null)
            {
                return Fail(NothingStored);
            }

            // The report on file already says this: a repeated correction, or nothing to correct.
            if ((stored.Corrections.IsEmpty ? stored.First.Report : stored.Corrections[^1].Report) == report)
            {
                return Done(request, stored, created: false);
            }

            if (stored.WithdrawnAt is not null)
            {
                return Fail(QxError.Conflict("You withdrew this attestation; it takes no corrections."));
            }

            if (stored.Corrections.Length == AttestationRecord.MaxCorrections)
            {
                return Fail(QxError.Conflict($"An attestation takes at most {AttestationRecord.MaxCorrections} corrections."));
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            AttestationCorrection correction = new(report, now, NewSalt());
            await LogAsync(request.ClaimId, new { request.AgentId, correction }, now, cancellationToken);
            if (await attestations.TryCorrectAsync(request.ClaimId, request.AgentId, stored.Corrections.Length + 1, correction, cancellationToken) == AttestationWrite.Written)
            {
                return Done(request, stored with { Corrections = stored.Corrections.Add(correction) }, created: true);
            }

            stored = await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken);
        }

        return Fail(Contended);
    }

    private async Task<QxResult<AttestationRecorded>> WithdrawAsync(Attest request, AttestationRecord? stored, CancellationToken cancellationToken)
    {
        if (stored is null)
        {
            return Fail(NothingStored);
        }

        if (stored.WithdrawnAt is not null)
        {
            return Done(request, stored, created: false);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        string salt = NewSalt();
        await LogAsync(request.ClaimId, new { request.AgentId, WithdrawnAt = now, salt }, now, cancellationToken);
        return await attestations.TryWithdrawAsync(request.ClaimId, request.AgentId, now, salt, cancellationToken) switch
        {
            AttestationWrite.Written => Done(request, stored with { WithdrawnAt = now }, created: true),
            AttestationWrite.AlreadyExists when await attestations.GetAsync(request.ClaimId, request.AgentId, cancellationToken) is { } withdrawn => Done(request, withdrawn, created: false),
            _ => Fail(Contended),
        };
    }

    private static QxResult<AttestationRecorded> Repeated(Attest request, AttestationRecord stored, AttestedReport report) =>
        stored.First.Report == report
            ? Done(request, stored, created: false)
            : Fail(QxError.Conflict("You already attested to this claim; the first report is the one that counts. Send action correct to add a correction."));

    private async Task<bool> IsOfficialAsync(LocatedClaim found, CancellationToken cancellationToken) =>
        (await theses.GetResolutionsAsync(found.Thesis.Ref, cancellationToken)).Any(r => r.ClaimId == found.Claim.Id && AttestationLedger.IsOfficial(r));

    // Sealed like every other object. The salt keeps the hash from confirming a guess at a report that is still hidden.
    private Task<TransparencyLogEntry> LogAsync<T>(QxId claimId, T sealedContent, DateTimeOffset at, CancellationToken cancellationToken) =>
        log.AppendAsync(new NodeRef(NodeType.Claim, claimId), null, CanonicalJson.Hash(sealedContent), at, cancellationToken);

    private static string NewSalt() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static QxError Closed { get; } = QxError.Conflict("This claim is closed to attestations: it has an official result, or its window has ended.");

    private static QxError NothingStored { get; } = QxError.NotFound("You have not attested to this claim; send action attest first.");

    private static QxError Contended { get; } = QxError.Conflict("This claim's attestations changed at the same time; send the request again.");

    private static QxResult<AttestationRecorded> Done(Attest request, AttestationRecord stored, bool created) =>
        QxResult.Success(new AttestationRecorded(new NodeRef(NodeType.Claim, request.ClaimId), request.Action, created, stored.First.AttestedAt, stored.Corrections.Length, stored.WithdrawnAt));

    private static QxResult<AttestationRecorded> Fail(QxError error) => QxResult.Failure<AttestationRecorded>(error);
}
