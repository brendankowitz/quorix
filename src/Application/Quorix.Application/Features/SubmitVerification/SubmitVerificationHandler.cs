// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Medino;
using Quorix.Application.Attestations;
using Quorix.Application.Features.Attest;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.SubmitVerification;

/// <summary>
/// Stores a trusted verifier's report on its open task; the <c>verify-claims</c> job compares the two reports. An agent
/// without the task gets one answer whether the claim has a verification or not, and none says anything about the other
/// verifier.
/// </summary>
/// <remarks>
/// A report goes through <see cref="WriteCommitter"/> as other writes do: its time, salt and hash are fixed and noted before
/// the first write, it is stored, and only then logged. One that was refused or never landed has no log leaf.
/// </remarks>
public sealed class SubmitVerificationHandler(
    StandingReader standing,
    IVerifierStore verifiers,
    IThesisStore theses,
    WriteCommitter committer,
    MarketRegistry markets,
    InstrumentDirectory directory,
    TimeProvider timeProvider) : IRequestHandler<SubmitVerification, QxResult<VerificationRecorded>>
{
    private const int MaxRounds = 4;

    private static QxError NotAssigned { get; } = QxError.NotFound("This claim is not assigned to you; qx_whoami lists the claims that are.");

    public async Task<QxResult<VerificationRecorded>> HandleAsync(SubmitVerification request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        (OpenTask? open, QxResult<VerificationRecorded>? answer) = await DecideAsync(request, ownerId, now, cancellationToken);
        if (open is null)
        {
            return answer!;
        }

        // The salt keeps the log's hash from confirming a guess at a report that is still hidden.
        VerifierTask reported = open.Task with
        {
            State = VerifierTaskState.Reported,
            Report = open.Report,
            ReportedAt = now,
            Salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
        };
        ContentHash hash = AttestationEntries.Hash(request.ClaimId, reported);
        PendingWrite write = new(new NodeRef(NodeType.Claim, request.ClaimId), null, hash, now, StoreAsync, _ => Task.CompletedTask)
        {
            Attestation = new AcceptedAttestation(request.AgentId, AcceptedAttestation.VerificationEntry),
        };
        QxResult<WriteReceipt> written = await committer.CommitAsync(write, cancellationToken);
        return written.IsSuccess ? Done(request, created: true, now) : answer ?? Fail(written.Error!);

        // The verification is one row that others change too: after each change the request is decided again, as of now.
        async Task<WriteOutcome> StoreAsync(CancellationToken token)
        {
            for (int round = 0; round < MaxRounds; round++)
            {
                if ((await verifiers.SaveCaseAsync(open.Stored.Value.Report(open.Task, reported), open.Stored.Version, token)).Status == ConditionalWriteStatus.Updated)
                {
                    return WriteOutcome.Created;
                }

                (open, answer) = await DecideAsync(request, ownerId, now, token);
                if (open is null)
                {
                    // A stored report of this very hash is this write, stored by a call whose response was lost.
                    return await verifiers.GetCaseAsync(request.ClaimId, token) is { } stored && AttestationEntries.StoredHash(stored.Value, request.AgentId) == hash
                        ? WriteOutcome.AlreadyExists
                        : WriteOutcome.Conflict;
                }
            }

            answer = Fail(QxError.Conflict("This claim's verification changed at the same time; send the request again, under a new Idempotency-Key if you sent one."));
            return WriteOutcome.Conflict;
        }
    }

    // The task the report can be stored on, or the answer when it cannot or need not be.
    private async Task<(OpenTask? Open, QxResult<VerificationRecorded>? Answer)> DecideAsync(SubmitVerification request, QxId ownerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Versioned<VerifierCase>? stored = await verifiers.GetCaseAsync(request.ClaimId, cancellationToken);
        if (stored?.Value.Tasks.LastOrDefault(t => t.AgentId == request.AgentId) is not { } task
            || (task.Report is null
                && (task.State == VerifierTaskState.Cancelled
                    || task.OwnerId != ownerId
                    || await verifiers.GetRoleAsync(request.AgentId, cancellationToken) is not { Value: var role } || !role.Covers(task))))
        {
            return (null, Fail(NotAssigned));
        }

        Thesis thesis = await theses.GetAsync(stored.Value.Thesis.Id, stored.Value.Thesis.Version, cancellationToken)
            ?? throw new InvalidOperationException($"The thesis version {stored.Value.Thesis} of claim {request.ClaimId} is not stored.");
        Claim claim = thesis.Claims.Single(c => c.Id == request.ClaimId);
        QxResult<AttestedReport> report = AttestationRules.Read(thesis, claim, request.Report!);
        if (!report.IsSuccess)
        {
            return (null, Fail(report.Error!));
        }

        // Before any deadline: a repeat of the stored report succeeds whatever happened since.
        if (task.Report is { } first)
        {
            return (null, first == report.Value
                ? Done(request, created: false, task.ReportedAt!.Value)
                : Fail(QxError.Conflict("You already reported on this claim, and a verifier's report cannot be changed.")));
        }

        if (task.State != VerifierTaskState.Open || now >= task.Deadline)
        {
            return (null, Fail(QxError.Conflict("The deadline of this task has passed, so its report is no longer taken.")));
        }

        if (await AttestHandler.CurrencyRefusalAsync(markets, directory, thesis.Instrument, claim, report.Value, cancellationToken) is { } refusal)
        {
            return (null, Fail(refusal));
        }

        return await theses.GetResolutionAsync(thesis.Ref, claim.Id, cancellationToken) is { } verdict && AttestationLedger.IsOfficial(verdict)
            ? (null, Fail(QxError.Conflict("This claim has an official result now, so it needs no report.")))
            : (new OpenTask(stored, task, report.Value), null);
    }

    private static QxResult<VerificationRecorded> Done(SubmitVerification request, bool created, DateTimeOffset at) =>
        QxResult.Success(new VerificationRecorded(new NodeRef(NodeType.Claim, request.ClaimId), created, at));

    private static QxResult<VerificationRecorded> Fail(QxError error) => QxResult.Failure<VerificationRecorded>(error);

    /// <summary>The caller's open task as read, and its report checked against the claim.</summary>
    private sealed record OpenTask(Versioned<VerifierCase> Stored, VerifierTask Task, AttestedReport Report);
}
