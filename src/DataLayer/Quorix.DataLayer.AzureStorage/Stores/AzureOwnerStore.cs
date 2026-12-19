// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="IOwnerStore"/> over the <c>Owners</c> table: the <c>profile</c> row and one <c>agent:{id}</c> row per agent.</summary>
public sealed class AzureOwnerStore(StorageTables tables) : IOwnerStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task<WriteOutcome> CreateAsync(Owner owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return Writes.InsertComparingAsync(_tables.Owners, AccountEntities.Owner(owner), cancellationToken);
    }

    public async Task<Versioned<Owner>?> GetAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await _tables.Owners.GetAsync(StorageKeys.ObjectPartition(ownerId), StorageKeys.Profile, cancellationToken) is { } row
            ? new Versioned<Owner>(AccountEntities.ToOwner(row), row.Token())
            : null;

    public Task<ConditionalWriteResult> UpdateAsync(Owner owner, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return _tables.Owners.TryReplaceAsync(AccountEntities.Owner(owner), expected, cancellationToken);
    }

    public async Task<Page<QxId>> ListAgentsAsync(QxId ownerId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Owners.QueryPageAsync(StorageKeys.ObjectPartition(ownerId), StorageKeys.OwnerAgentPrefix, limit, continuationToken, cancellationToken);
        bool[] current = await Task.WhenAll(page.Items.Select(row => IsCurrentAsync(ownerId, row, cancellationToken)));
        return new Page<QxId>([.. page.Items.Where((_, i) => current[i]).Select(r => Values.Id(r, "a"))], page.ContinuationToken);
    }

    /// <summary>
    /// True when the agent's profile still names this owner. An owner row left by an agent update that
    /// crashed before removing it is repaired here: it is skipped and deleted if unchanged since it was read.
    /// </summary>
    private async Task<bool> IsCurrentAsync(QxId ownerId, TableEntity row, CancellationToken cancellationToken)
    {
        TableEntity? profile = await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(Values.Id(row, "a")), StorageKeys.Profile, cancellationToken);
        if (profile is not null && Values.OptionalId(profile, "o") == ownerId)
        {
            return true;
        }

        await _tables.Owners.DeleteIfUnchangedAsync(row, cancellationToken);
        return false;
    }
}
