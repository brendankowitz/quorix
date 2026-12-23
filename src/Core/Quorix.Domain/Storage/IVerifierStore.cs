// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>
/// Trusted verifiers (Amendment A1, section 5): who holds the role, each claim's verification, and each verifier's
/// tasks. Roles and cases are replaced only with the token they were read with, so racing changes never merge.
/// </summary>
public interface IVerifierStore
{
    /// <summary>The agent's role, revoked ones included; null when it never had one.</summary>
    Task<Versioned<VerifierRole>?> GetRoleAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>Inserts the role (<paramref name="expected"/> null) or replaces the one read with that token.</summary>
    Task<ConditionalWriteResult> SaveRoleAsync(VerifierRole role, VersionToken? expected, CancellationToken cancellationToken);

    /// <summary>
    /// The agents that have a role, revoked ones included, in agent order; read each with <see cref="GetRoleAsync"/>, so one
    /// damaged role stops no other. A page may be empty and still be followed by another.
    /// </summary>
    Task<Page<QxId>> ListRolesAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>The claim's verification, or null when none was asked for; one point read.</summary>
    Task<Versioned<VerifierCase>?> GetCaseAsync(QxId claimId, CancellationToken cancellationToken);

    /// <summary>Inserts the case (<paramref name="expected"/> null) or replaces the one read with that token.</summary>
    /// <exception cref="ArgumentException">A task and its report do not agree (<see cref="VerifierTask.IsConsistent"/>).</exception>
    Task<ConditionalWriteResult> SaveCaseAsync(VerifierCase verification, VersionToken? expected, CancellationToken cancellationToken);

    /// <summary>
    /// Lists the claim under the agent. Written before the agent's task and removed after it ends, so the list can name
    /// a claim the agent has no open task on, never miss one: readers check the case. Idempotent.
    /// </summary>
    Task AddTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken);

    /// <summary>Takes the claim off the agent's list. Idempotent.</summary>
    Task RemoveTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken);

    /// <summary>The claims listed under the agent, oldest claim first. A page may be empty and still be followed by another.</summary>
    Task<Page<QxId>> ListTasksAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken);
}
