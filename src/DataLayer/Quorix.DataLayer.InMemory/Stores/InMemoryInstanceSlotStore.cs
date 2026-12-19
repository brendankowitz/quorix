// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IInstanceSlotStore"/>.</summary>
public sealed class InMemoryInstanceSlotStore(InMemoryDatabase database) : IInstanceSlotStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<Versioned<InstanceSlotLease>?> TryClaimAsync(InstanceSlotLease lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lock (_db.Gate)
        {
            if (_db.InstanceSlots.TryGetValue((lease.Pool, lease.Slot), out (InstanceSlotLease Lease, VersionToken Token) stored) && stored.Lease.ExpiresAt > now)
            {
                return Task.FromResult<Versioned<InstanceSlotLease>?>(null);
            }

            return Task.FromResult<Versioned<InstanceSlotLease>?>(Store(lease));
        }
    }

    public Task<Versioned<InstanceSlotLease>?> TryRenewAsync(InstanceSlotLease lease, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lock (_db.Gate)
        {
            return Task.FromResult(
                _db.InstanceSlots.TryGetValue((lease.Pool, lease.Slot), out (InstanceSlotLease Lease, VersionToken Token) stored) && stored.Token == expected
                    ? Store(lease)
                    : null);
        }
    }

    public Task ReleaseAsync(string pool, int slot, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.InstanceSlots.TryGetValue((pool, slot), out (InstanceSlotLease Lease, VersionToken Token) stored) && stored.Token == expected)
            {
                _db.InstanceSlots.Remove((pool, slot));
            }
        }

        return Task.CompletedTask;
    }

    private Versioned<InstanceSlotLease> Store(InstanceSlotLease lease)
    {
        VersionToken token = _db.NextToken();
        _db.InstanceSlots[(lease.Pool, lease.Slot)] = (lease, token);
        return new Versioned<InstanceSlotLease>(lease, token);
    }
}
