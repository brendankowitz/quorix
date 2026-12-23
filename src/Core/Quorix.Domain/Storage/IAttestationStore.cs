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
/// <remarks>
/// No write can make what is derived drift from the histories, so only damage from outside can. A write does not repair
/// it: one that would build on damaged rows stores nothing and throws <see cref="DamagedAttestationsException"/>, and the
/// aggregates rebuild repairs the claim (<see cref="RecountAsync"/>). A repeat of a stored record is still answered.
/// </remarks>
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
    /// <paramref name="generation"/>. Refused as <see cref="AttestationWrite.Outdated"/> when a later decision, or the
    /// opposite one of the same generation, is already
    /// recorded for the agent: that one was made before the report named the owner it is filed under, so it is never taken
    /// over. It only says that <paramref name="counted"/> must be read again, for that owner.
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
    /// in line. Recorded even when no report has landed, so that one with an older decision is refused. Writes nothing when a decision of that
    /// generation or a later one is stored.
    /// </summary>
    /// <returns>The state stored for the attester, which may hold a later decision; null when other writes to the claim kept winning.</returns>
    Task<AttesterState?> DecideAsync(QxId claimId, QxId agentId, bool counted, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// Closes the claim to new reports, for an official result. A report whose write came first is stored; one that comes
    /// after answers <see cref="AttestationWrite.Closed"/>, whatever becomes of the counts. Idempotent, and never refused
    /// for damage.
    /// </summary>
    /// <returns>True when the claim has a report, told by the counts or by the reports themselves, as either can be lost.</returns>
    Task<bool> CloseAsync(QxId claimId, CancellationToken cancellationToken);

    /// <summary>The counts; <see cref="AttestationCounts.None"/> for a claim nobody attested to. One point read.</summary>
    Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken);

    /// <summary>One agent's history on the claim, or null when it has none.</summary>
    Task<AttestationRecord?> GetAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the claim's histories in agent ID order. A history that cannot be read has its place in the page like any
    /// other, and the pages go on past it. So has one of which a row was lost, as far as what is derived about its attester
    /// still shows it. A page can be empty and have a token. The caller decides who may see the histories, on every page: the
    /// token, which encodes the last attester's ID, is handed only to a reader that may see the reports, and gives no right to them.
    /// </summary>
    Task<Page<StoredAttestation>> ListAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>A page of the claims listed for the agent, newest first. A claim can be listed twice, or have no report.</summary>
    Task<Page<QxId>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// One step of correcting everything derived about the claim, for the aggregates rebuild only: each attester's owner,
    /// stance and withdrawal from its history, then the owner tallies and the counts. A report or a withdrawal that was lost
    /// or does not read counts as what is stored about its attester says: that stays, and its agent cannot report again. A standing decision is in no history,
    /// so one that is stored is kept, and one that was lost is taken from <paramref name="standing"/>: it comes back at the
    /// attester's current generation, in the write that restores it, so no older decision can win after it. The store
    /// keeps where the recount is, so any caller goes on with it by calling again. Until it is finished the counts read as
    /// they were before it and the claim refuses every change but a closure
    /// (<see cref="DamagedAttestationsException"/>), and every decision, as whether one changes anything is not sure yet.
    /// </summary>
    /// <param name="claimId">The claim.</param>
    /// <param name="limit">The most attesters, or tallies to remove or check, of this step; a store may do fewer.</param>
    /// <param name="standing">Whether an agent's report filed under an owner (null before it reported) counts now, and the generation of that decision, read from storage.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <returns>Null when other writes to the claim kept winning.</returns>
    Task<AttestationRecount?> RecountAsync(QxId claimId, int limit, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken);
}
