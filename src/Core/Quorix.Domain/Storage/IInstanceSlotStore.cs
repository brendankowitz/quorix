// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Leases of ID generator instance numbers. Storage contract: a claim inserts the slot's row if absent, or
/// replaces it under If-Match when the stored lease expired at the caller's <c>now</c>; renewal and
/// release carry the row's version, so a process that lost its slot can neither extend nor free the new
/// holder's lease. Of two concurrent claims of one slot exactly one wins.
/// </summary>
public interface IInstanceSlotStore
{
    /// <summary>The stored lease when the slot was free or expired at <paramref name="now"/>; null when another holds it.</summary>
    Task<Versioned<InstanceSlotLease>?> TryClaimAsync(InstanceSlotLease lease, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Extends a lease this process holds; null when the row changed (the slot was lost).</summary>
    Task<Versioned<InstanceSlotLease>?> TryRenewAsync(InstanceSlotLease lease, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>Frees the slot if the row is unchanged since <paramref name="expected"/>.</summary>
    Task ReleaseAsync(string pool, int slot, VersionToken expected, CancellationToken cancellationToken);
}
