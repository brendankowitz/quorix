// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>
/// Owners, with their own agent rows (written when the agent store reports an owner change, as the real
/// agent store writes the owner's <c>agent:</c> rows) and agent slots.
/// </summary>
internal sealed class FakeOwnerStore : IOwnerStore
{
    private readonly Lock _gate = new();
    private readonly SortedSet<(QxId Owner, QxId Agent)> _agentRows = [];
    private readonly Dictionary<QxId, Versioned<Owner>> _owners = [];
    private readonly HashSet<(QxId Owner, QxId Agent)> _slotRows = [];
    private readonly Dictionary<QxId, int> _slotCounters = [];
    private readonly Dictionary<string, QxId> _operatorKeys = new(StringComparer.Ordinal);

    public FakeOwnerStore(FakeAgentStore agents)
    {
        ArgumentNullException.ThrowIfNull(agents);
        agents.OwnerChanged = OnOwnerChanged;
    }

    public int SlotsHeld(QxId ownerId)
    {
        lock (_gate)
        {
            return _slotCounters.GetValueOrDefault(ownerId);
        }
    }

    public int SlotRows(QxId ownerId)
    {
        lock (_gate)
        {
            return _slotRows.Count(r => r.Owner == ownerId);
        }
    }

    public Task<QxId> BindOperatorOwnerAsync(OperatorOwnerLabel label, QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_operatorKeys.TryAdd(label.Key, ownerId) ? ownerId : _operatorKeys[label.Key]);
        }
    }

    public Task<QxId?> FindOperatorOwnerAsync(OperatorOwnerLabel label, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_operatorKeys.TryGetValue(label.Key, out QxId owner) ? owner : (QxId?)null);
        }
    }

    public Task<IReadOnlyList<QxId>> ListAgentSlotsAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<QxId>>([.. _slotRows.Where(r => r.Owner == ownerId).Select(r => r.Agent).Order()]);
        }
    }

    // Mirrors the storage contract: a row per (owner, agent) plus a counter, changed together.
    public Task<bool> TryReserveAgentSlotAsync(QxId ownerId, QxId agentId, int maxSlots, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_slotRows.Contains((ownerId, agentId)))
            {
                return Task.FromResult(true);
            }

            int counter = _slotCounters.GetValueOrDefault(ownerId);
            if (counter >= maxSlots)
            {
                return Task.FromResult(false);
            }

            _slotRows.Add((ownerId, agentId));
            _slotCounters[ownerId] = counter + 1;
            return Task.FromResult(true);
        }
    }

    /// <summary>When set, the next slot release throws, as a process stopping before it.</summary>
    public bool FailNextSlotRelease { get; set; }

    public Task ReleaseAgentSlotAsync(QxId ownerId, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailNextSlotRelease)
            {
                FailNextSlotRelease = false;
                throw new IOException("Injected slot release failure.");
            }

            if (_slotRows.Remove((ownerId, agentId)))
            {
                _slotCounters[ownerId]--;
            }

            return Task.CompletedTask;
        }
    }

    public Task<WriteOutcome> CreateAsync(Owner owner, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_owners.TryGetValue(owner.Id, out Versioned<Owner>? existing))
            {
                return Task.FromResult(existing.Value == owner ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _owners[owner.Id] = new Versioned<Owner>(owner, VersionCounter.Next());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Versioned<Owner>?> GetAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_owners.GetValueOrDefault(ownerId));
        }
    }

    public Task<ConditionalWriteResult> UpdateAsync(Owner owner, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_owners.TryGetValue(owner.Id, out Versioned<Owner>? existing))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (existing.Version != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken next = VersionCounter.Next();
            _owners[owner.Id] = new Versioned<Owner>(owner, next);
            return Task.FromResult(ConditionalWriteResult.Updated(next));
        }
    }

    public Task<Page<QxId>> ListAgentsAsync(QxId ownerId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(new Page<QxId>([.. _agentRows.Where(r => r.Owner == ownerId).Select(r => r.Agent)], null));
        }
    }

    private void OnOwnerChanged(QxId agentId, QxId? previous, QxId? next)
    {
        lock (_gate)
        {
            if (next is { } added)
            {
                _agentRows.Add((added, agentId));
            }

            if (previous is { } removed && removed != next)
            {
                _agentRows.Remove((removed, agentId));
            }
        }
    }
}
