// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>
/// Peer attestations and their counts (Amendment A1, sections 4 and 9). A claim's reports, what is derived about each
/// attester and the counts share one partition, so every change to them is one transaction conditional on the rows it
/// read: a report is never stored uncounted, nor counted without being stored.
/// </summary>
public interface IAttestationStore
{
    /// <summary>
    /// Lists <paramref name="claimId"/> under the agent (<see cref="ListByAgentAsync"/>). Call it before reading the
    /// agent's standing for <see cref="TryAddAsync"/>: a ban stored after that read is followed by a walk over this
    /// list, which then finds the claim. A listing whose report never lands is harmless.
    /// </summary>
    Task IndexAsync(QxId agentId, QxId claimId, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the agent's first report and counts it when <paramref name="counted"/>, decided at the standing
    /// <paramref name="generation"/>; a later decision already recorded for the agent is used instead.
    /// </summary>
    Task<AttestationWrite> TryAddAsync(Attestation attestation, bool counted, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// Stores correction <paramref name="number"/> (from 1) of the agent's report, insert-if-absent, in one step with the
    /// check that the report and every earlier correction are stored (<see cref="AttestationWrite.NotFound"/>) and that
    /// it is not withdrawn (<see cref="AttestationWrite.Withdrawn"/>): no correction ever follows a withdrawal.
    /// </summary>
    Task<AttestationWrite> TryCorrectAsync(QxId claimId, QxId agentId, int number, AttestationCorrection correction, CancellationToken cancellationToken);

    /// <summary>Withdraws the agent's report: kept, and out of the counts for good.</summary>
    Task<AttestationWrite> TryWithdrawAsync(QxId claimId, QxId agentId, DateTimeOffset at, string salt, CancellationToken cancellationToken);

    /// <summary>
    /// Records whether the agent's standing at <paramref name="generation"/> lets its report count, and brings the counts
    /// in line. Recorded even when no report has landed, for the report to take. Writes nothing when a decision of that
    /// generation or a later one is stored and the derived rows are present.
    /// </summary>
    /// <returns>The state stored for the attester, which may hold a later decision; null when other writes to the claim kept winning.</returns>
    Task<AttesterState?> DecideAsync(QxId claimId, QxId agentId, bool counted, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// Closes the claim to new reports, for an official result. A report whose write came first is stored; one that comes
    /// after answers <see cref="AttestationWrite.Closed"/>, whatever becomes of the counts. Idempotent.
    /// </summary>
    /// <returns>True when the claim has a report.</returns>
    Task<bool> CloseAsync(QxId claimId, CancellationToken cancellationToken);

    /// <summary>The counts; <see cref="AttestationCounts.None"/> for a claim nobody attested to. One point read.</summary>
    Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken);

    /// <summary>One agent's history on the claim, or null when it has none.</summary>
    Task<AttestationRecord?> GetAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the claim's histories in agent ID order. The caller decides who may see them, on every page: the token,
    /// which encodes the last attester's ID, is handed only to a reader that may see the reports, and gives no right to them.
    /// </summary>
    Task<Page<AttestationRecord>> ListAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>A page of the claims listed for the agent, newest first. A claim can be listed twice, or have no report.</summary>
    Task<Page<QxId>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Corrects everything derived about the claim, for the aggregates rebuild: each attester's owner, stance and
    /// withdrawal from its history (only the decision is taken from the state, so run <see cref="DecideAsync"/> for each
    /// attester first), then the owner tallies and the counts. Reads the whole claim.
    /// </summary>
    /// <returns>False when other writes to the claim kept winning.</returns>
    Task<bool> RecountAsync(QxId claimId, CancellationToken cancellationToken);
}
