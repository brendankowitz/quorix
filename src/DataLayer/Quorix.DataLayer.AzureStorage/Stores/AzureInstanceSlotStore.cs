// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IInstanceSlotStore"/> in <c>InstanceSlots</c>: partition the pool, row the slot as two digits.
/// Properties: <c>h</c> holder, <c>x</c> expiry ticks. A claim is an insert, or an If-Match replace of an
/// expired row read just before, so two claimers of one expired slot cannot both win.
/// </summary>
public sealed class AzureInstanceSlotStore(StorageTables tables) : IInstanceSlotStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<Versioned<InstanceSlotLease>?> TryClaimAsync(InstanceSlotLease lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        TableEntity entity = Write(lease);
        if (await _tables.InstanceSlots.TryAddAsync(entity, cancellationToken) is { } added)
        {
            return new Versioned<InstanceSlotLease>(lease, added);
        }

        TableEntity? stored = await _tables.InstanceSlots.GetAsync(entity.PartitionKey, entity.RowKey, cancellationToken);
        if (stored is null || Values.Time(stored, "x") > now)
        {
            // Held by another, or released between the insert and the read (the next attempt takes it).
            return null;
        }

        ConditionalWriteResult replaced = await _tables.InstanceSlots.TryReplaceAsync(entity, new VersionToken(stored.ETag.ToString()), cancellationToken);
        return replaced.Status == ConditionalWriteStatus.Updated ? new Versioned<InstanceSlotLease>(lease, replaced.Version!.Value) : null;
    }

    public async Task<Versioned<InstanceSlotLease>?> TryRenewAsync(InstanceSlotLease lease, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ConditionalWriteResult replaced = await _tables.InstanceSlots.TryReplaceAsync(Write(lease), expected, cancellationToken);
        return replaced.Status == ConditionalWriteStatus.Updated ? new Versioned<InstanceSlotLease>(lease, replaced.Version!.Value) : null;
    }

    public Task ReleaseAsync(string pool, int slot, VersionToken expected, CancellationToken cancellationToken) =>
        _tables.InstanceSlots.DeleteIfUnchangedAsync(new TableEntity(pool, Row(slot)) { ETag = new ETag(expected.Value) }, cancellationToken);

    private static string Row(int slot) => slot.ToString("D2", CultureInfo.InvariantCulture);

    private static TableEntity Write(InstanceSlotLease lease) => new(lease.Pool, Row(lease.Slot))
    {
        ["h"] = lease.Holder,
        ["x"] = Values.Ticks(lease.ExpiresAt),
    };
}
