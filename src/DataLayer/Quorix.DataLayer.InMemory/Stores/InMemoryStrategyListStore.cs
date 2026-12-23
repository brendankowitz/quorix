// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IStrategyListStore"/>. Its two rows are one entry, so neither can be missing alone.</summary>
public sealed class InMemoryStrategyListStore(InMemoryDatabase database) : IStrategyListStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> TryAddAsync(QxId strategyId, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.StrategyList.TryAdd(strategyId, agentId) ? WriteOutcome.Created : WriteOutcome.AlreadyExists);
        }
    }

    public Task<Page<StrategyListRow>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ReadAsync("strategy-list", _ => true, limit, continuationToken);

    public Task<Page<StrategyListRow>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ReadAsync($"strategy-list:{agentId}", author => author == agentId, limit, continuationToken);

    private Task<Page<StrategyListRow>> ReadAsync(string scope, Func<QxId, bool> includes, int limit, string? continuationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                scope,
                _db.StrategyList.Where(row => includes(row.Value)).Select(row => (OrderKeys.ReverseTime(row.Key), new StrategyListRow(row.Key, row.Value))),
                limit,
                continuationToken));
        }
    }
}
