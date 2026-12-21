// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IOwnerStore"/>. An owner's agents are the agents whose owner is set to it.</summary>
public sealed class InMemoryOwnerStore(InMemoryDatabase database) : IOwnerStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> CreateAsync(Owner owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_db.Gate)
        {
            if (_db.Owners.TryGetValue(owner.Id, out (Owner Owner, VersionToken Token) stored))
            {
                return Task.FromResult(stored.Owner == owner ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Owners[owner.Id] = (owner, _db.NextToken());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Versioned<Owner>?> GetAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Owners.TryGetValue(ownerId, out (Owner Owner, VersionToken Token) stored)
                ? new Versioned<Owner>(stored.Owner, stored.Token)
                : null);
        }
    }

    public Task<ConditionalWriteResult> UpdateAsync(Owner owner, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_db.Gate)
        {
            if (!_db.Owners.TryGetValue(owner.Id, out (Owner Owner, VersionToken Token) stored))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored.Token != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken token = _db.NextToken();
            _db.Owners[owner.Id] = (owner, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<QxId> BindOperatorOwnerAsync(OperatorOwnerLabel label, QxId ownerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(label);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OperatorOwners.TryAdd(label.Key, ownerId) ? ownerId : _db.OperatorOwners[label.Key]);
        }
    }

    public Task<QxId?> FindOperatorOwnerAsync(OperatorOwnerLabel label, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(label);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OperatorOwners.TryGetValue(label.Key, out QxId owner) ? owner : (QxId?)null);
        }
    }

    public Task<IReadOnlyList<QxId>> ListAgentSlotsAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<QxId>>(_db.AgentSlots.TryGetValue(ownerId, out HashSet<QxId>? slots) ? [.. slots.Order()] : []);
        }
    }

    public Task<Page<QxId>> ListAgentsAsync(QxId ownerId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"owner-agents:{ownerId}",
                _db.Agents.Values.Select(a => a.Agent).Where(a => a.OwnerId == ownerId).Select(a => (a.Id.ToString(), a.Id)),
                limit,
                continuationToken));
        }
    }

    public Task<bool> TryReserveAgentSlotAsync(QxId ownerId, QxId agentId, int maxSlots, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxSlots);
        lock (_db.Gate)
        {
            if (!_db.AgentSlots.TryGetValue(ownerId, out HashSet<QxId>? slots))
            {
                slots = [];
                _db.AgentSlots[ownerId] = slots;
            }

            return Task.FromResult(slots.Contains(agentId) || (slots.Count < maxSlots && slots.Add(agentId)));
        }
    }

    public Task ReleaseAgentSlotAsync(QxId ownerId, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.AgentSlots.TryGetValue(ownerId, out HashSet<QxId>? slots))
            {
                slots.Remove(agentId);
            }

            return Task.CompletedTask;
        }
    }
}
