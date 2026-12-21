// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// The moderator role as one row, <c>role:moderator</c>, in the owner's partition of <c>OwnerCredentials</c>:
/// <c>b</c> who assigned it, <c>t</c> when. Assigning is an insert, so a repeat keeps the first row.
/// </summary>
public sealed class AzureModeratorStore(StorageTables tables) : IModeratorStore
{
    private const string RoleRow = "role:moderator";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    private TableClient Table => _tables.OwnerCredentials;

    public async Task<bool> AssignAsync(ModeratorAssignment assignment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        TableEntity row = new(StorageKeys.ObjectPartition(assignment.OwnerId), RoleRow)
        {
            ["b"] = assignment.AssignedBy,
            ["t"] = Values.Ticks(assignment.AssignedAt),
        };
        return await Table.TryAddAsync(row, cancellationToken) is not null;
    }

    public async Task<bool> RevokeAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        // Whether the row was there is only reported; the delete is what matters and is safe to repeat.
        string partition = StorageKeys.ObjectPartition(ownerId);
        bool held = await Table.GetAsync(partition, RoleRow, cancellationToken) is not null;
        await Table.DeleteIfExistsAsync(partition, RoleRow, cancellationToken);
        return held;
    }

    public async Task<ModeratorAssignment?> GetAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), RoleRow, cancellationToken) is { } row
            ? new ModeratorAssignment(ownerId, Values.String(row, "b"), Values.Time(row, "t"))
            : null;
}
