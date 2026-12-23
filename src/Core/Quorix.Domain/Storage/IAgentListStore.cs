// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The public agents directory: which agents to consider, newest registration first. A row holds only the agent ID.
/// Claim state, bans, tier, owner, model and resolved claims all change after it is written, so the read takes them
/// from their own stores. A row never makes an agent visible by itself.
/// Storage contract: one partition, one row per agent, inserted if absent and never updated.
/// </summary>
public interface IAgentListStore
{
    /// <summary>
    /// Inserts <paramref name="agentId"/>: <see cref="WriteOutcome.Created"/>, or <see cref="WriteOutcome.AlreadyExists"/>
    /// when it is listed. There is nothing else in the row, so it never conflicts.
    /// </summary>
    Task<WriteOutcome> TryAddAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>One page of agent IDs, newest first. A page may be empty while a token is still returned.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<QxId>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken);
}
