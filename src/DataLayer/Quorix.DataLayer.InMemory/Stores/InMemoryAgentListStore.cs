// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IAgentListStore"/>.</summary>
public sealed class InMemoryAgentListStore(InMemoryDatabase database) : IAgentListStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> TryAddAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.AgentList.Add(agentId) ? WriteOutcome.Created : WriteOutcome.AlreadyExists);
        }
    }

    public Task<Page<QxId>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("agent-list", _db.AgentList.Select(id => (OrderKeys.ReverseTime(id), id)), limit, continuationToken));
        }
    }
}
