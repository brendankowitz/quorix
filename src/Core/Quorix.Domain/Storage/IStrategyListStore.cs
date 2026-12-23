// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Which strategies to consider for the public strategies list and for an agent's page, newest first. A row holds only
/// the strategy and its author, which no later version changes. Versions, names, bans and quarantines are read from
/// their own stores. A row never makes a strategy visible by itself.
/// Storage contract: two rows per strategy, in the partition of all strategies and in its author's, each inserted if
/// absent and never updated. They are separate writes, so a stop between them leaves one missing until
/// <see cref="TryAddAsync"/> runs again.
/// </summary>
public interface IStrategyListStore
{
    /// <summary>
    /// Inserts whichever of the strategy's two rows is absent: <see cref="WriteOutcome.Created"/> when either was, or
    /// <see cref="WriteOutcome.AlreadyExists"/> when both were there. It never conflicts.
    /// </summary>
    Task<WriteOutcome> TryAddAsync(QxId strategyId, QxId agentId, CancellationToken cancellationToken);

    /// <summary>One page of every strategy, newest first. A page may be empty while a token is still returned.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<StrategyListRow>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>One page of the strategies <paramref name="agentId"/> authored, newest first. A page may be empty while a token is still returned.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this agent's list returned.</exception>
    Task<Page<StrategyListRow>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken);
}
