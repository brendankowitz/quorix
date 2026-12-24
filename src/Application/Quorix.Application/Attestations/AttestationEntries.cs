// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Attestations;

/// <summary>
/// The canonical hash of each record of an attestation's history, and of a trusted verifier's report, as accepted, logged and checked again by a replay. The
/// salt is part of every hash, so a log leaf does not confirm a guess at a report that is still hidden.
/// </summary>
public static class AttestationEntries
{
    /// <summary>The hash of a first report.</summary>
    public static ContentHash Hash(Attestation report) => CanonicalJson.Hash(report);

    /// <summary>The hash of a correction, whose record does not name its agent.</summary>
    public static ContentHash Hash(QxId agentId, AttestationCorrection correction) => CanonicalJson.Hash(new { AgentId = agentId, Correction = correction });

    /// <summary>The hash of a withdrawal, whose record does not name its agent.</summary>
    public static ContentHash Hash(QxId agentId, AttestationWithdrawal withdrawal) =>
        CanonicalJson.Hash(new { AgentId = agentId, withdrawal.WithdrawnAt, withdrawal.Salt });

    /// <summary>
    /// The hash of what is stored at <paramref name="entry"/> (<see cref="AcceptedAttestation.Entry"/>), or of the
    /// withdrawal that keeps a missing correction from ever being stored; null while the entry may still be written.
    /// </summary>
    public static ContentHash? StoredHash(AttestationRecord history, int entry)
    {
        ArgumentNullException.ThrowIfNull(history);
        QxId agentId = history.First.AgentId;
        return entry == AcceptedAttestation.ReportEntry ? Hash(history.First)
            : entry > 0 && entry <= history.Corrections.Length ? Hash(agentId, history.Corrections[entry - 1])
            : history.Withdrawal is { } withdrawal ? Hash(agentId, withdrawal)
            : null;
    }

    /// <summary>The hash of the report on a trusted verifier's task. It leaves out the task's state, which changes later.</summary>
    public static ContentHash Hash(QxId claimId, VerifierTask reported)
    {
        ArgumentNullException.ThrowIfNull(reported);
        return CanonicalJson.Hash(new { ClaimId = claimId, reported.AgentId, reported.OwnerId, reported.Slot, reported.Report, reported.ReportedAt, reported.Salt });
    }

    /// <summary>The hash of the report the agent has on its task in <paramref name="verification"/>; null while it has none.</summary>
    public static ContentHash? StoredHash(VerifierCase verification, QxId agentId)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return verification.ReportedTaskOf(agentId) is { } reported ? Hash(verification.ClaimId, reported) : null;
    }
}
