// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>An <see cref="IInstanceSlotStore"/> with the storage contract's semantics, plus a switch that makes every call fail.</summary>
internal sealed class FakeInstanceSlotStore : IInstanceSlotStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(string, int), Versioned<InstanceSlotLease>> _slots = [];

    public bool Unreachable { get; set; }

    public Task<Versioned<InstanceSlotLease>?> TryClaimAsync(InstanceSlotLease lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ThrowIfUnreachable();
            return Task.FromResult(_slots.TryGetValue((lease.Pool, lease.Slot), out Versioned<InstanceSlotLease>? stored) && stored.Value.ExpiresAt > now ? null : Store(lease));
        }
    }

    public Task<Versioned<InstanceSlotLease>?> TryRenewAsync(InstanceSlotLease lease, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ThrowIfUnreachable();
            return Task.FromResult(_slots.TryGetValue((lease.Pool, lease.Slot), out Versioned<InstanceSlotLease>? stored) && stored.Version == expected ? Store(lease) : null);
        }
    }

    public Task ReleaseAsync(string pool, int slot, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ThrowIfUnreachable();
            if (_slots.TryGetValue((pool, slot), out Versioned<InstanceSlotLease>? stored) && stored.Version == expected)
            {
                _slots.Remove((pool, slot));
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Overwrites a slot as another process would after taking it over.</summary>
    public void Steal(string pool, int slot, DateTimeOffset expiresAt)
    {
        lock (_gate)
        {
            Store(new InstanceSlotLease(pool, slot, "thief", expiresAt));
        }
    }

    private Versioned<InstanceSlotLease>? Store(InstanceSlotLease lease)
    {
        Versioned<InstanceSlotLease> stored = new(lease, VersionCounter.Next());
        _slots[(lease.Pool, lease.Slot)] = stored;
        return stored;
    }

    private void ThrowIfUnreachable()
    {
        if (Unreachable)
        {
            throw new IOException("Storage is unreachable.");
        }
    }
}
