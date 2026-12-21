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
/// <c>m</c> whether the owner holds the role, <c>b</c> who set that and <c>t</c> when, and <c>o</c> the order of
/// the latest request applied. A revocation keeps the row with <c>m</c> false, so its order still refuses an
/// older assignment that arrives later.
/// </summary>
public sealed class AzureModeratorStore(StorageTables tables) : IModeratorStore
{
    private const string RoleRow = "role:moderator";
    private const int MaxAttempts = 16;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    private TableClient Table => _tables.OwnerCredentials;

    public async Task<ModeratorWrite> ApplyAsync(ModeratorRoleChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        string partition = StorageKeys.ObjectPartition(change.OwnerId);

        // Read, decide, write under the row's version: a request that lost the race reads again and decides against
        // what won, so the greatest order always ends up stored, whatever the arrival order.
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (await Table.GetAsync(partition, RoleRow, cancellationToken) is not { } row)
            {
                if (await Table.TryAddAsync(Row(partition, change.Moderator, change.ChangedBy, change.ChangedAt, change.Order), cancellationToken) is not null)
                {
                    return change.Moderator ? ModeratorWrite.Applied : ModeratorWrite.Unchanged;
                }

                continue;
            }

            bool held = Values.Bool(row, "m");
            long order = Values.Long(row, "o");
            if (change.Order < order || (change.Order == order && change.Moderator != held))
            {
                return ModeratorWrite.Stale;
            }

            // The same role keeps who set it first and when; only the order moves on.
            TableEntity next = change.Moderator == held
                ? Row(partition, held, Values.String(row, "b"), Values.Time(row, "t"), change.Order)
                : Row(partition, change.Moderator, change.ChangedBy, change.ChangedAt, change.Order);
            if ((await Table.TryReplaceAsync(next, row.Token(), cancellationToken)).Status == ConditionalWriteStatus.Updated)
            {
                return change.Moderator == held ? ModeratorWrite.Unchanged : ModeratorWrite.Applied;
            }
        }

        throw new InvalidOperationException($"The moderator role of owner {change.OwnerId} kept changing; the request was not applied.");
    }

    public async Task<ModeratorAssignment?> GetAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), RoleRow, cancellationToken) is { } row && Values.Bool(row, "m")
            ? new ModeratorAssignment(ownerId, Values.String(row, "b"), Values.Time(row, "t"))
            : null;

    private static TableEntity Row(string partition, bool moderator, string changedBy, DateTimeOffset changedAt, long order) =>
        new(partition, RoleRow)
        {
            ["m"] = moderator,
            ["b"] = changedBy,
            ["t"] = Values.Ticks(changedAt),
            ["o"] = order,
        };
}
