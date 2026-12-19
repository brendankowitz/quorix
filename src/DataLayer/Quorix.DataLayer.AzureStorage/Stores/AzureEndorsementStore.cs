// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IEndorsementStore"/> over the <c>Endorsements</c> table: partition = target, row = agent,
/// so one endorsement per agent per target is enforced by the key. An update merges only the strength
/// property under the caller's ETag; any other difference is refused.
/// </summary>
public sealed class AzureEndorsementStore(StorageTables tables) : IEndorsementStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> TryAddAsync(Endorsement endorsement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endorsement);
        return await _tables.Endorsements.TryAddAsync(GraphEntities.Endorsement(endorsement), cancellationToken) is not null;
    }

    public async Task<Versioned<Endorsement>?> GetAsync(NodeRef target, QxId agentId, CancellationToken cancellationToken) =>
        await _tables.Endorsements.GetAsync(StorageKeys.NodePartition(target), agentId.ToString(), cancellationToken) is { } row
            ? new Versioned<Endorsement>(GraphEntities.ToEndorsement(row), row.Token())
            : null;

    public async Task<ConditionalWriteResult> UpdateAsync(Endorsement endorsement, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endorsement);
        Versioned<Endorsement>? stored = await GetAsync(endorsement.Target, endorsement.AgentId, cancellationToken);
        if (stored is null)
        {
            return ConditionalWriteResult.NotFound;
        }

        if (stored.Version != expected)
        {
            return ConditionalWriteResult.PreconditionFailed;
        }

        if (endorsement with { Strength = stored.Value.Strength } != stored.Value)
        {
            throw new ArgumentException("An endorsement update changes only its strength; the owner and creation time are fixed.", nameof(endorsement));
        }

        TableEntity strengthOnly = new(StorageKeys.NodePartition(endorsement.Target), endorsement.AgentId.ToString()) { ["s"] = endorsement.Strength };
        try
        {
            Azure.Response response = await _tables.Endorsements.UpdateEntityAsync(strengthOnly, new Azure.ETag(expected.Value), TableUpdateMode.Merge, cancellationToken);
            return ConditionalWriteResult.Updated(new VersionToken(response.Headers.ETag?.ToString() ?? throw new InvalidOperationException("The table service returned no ETag.")));
        }
        catch (Azure.RequestFailedException exception) when (exception.Status == 412)
        {
            return ConditionalWriteResult.PreconditionFailed;
        }
        catch (Azure.RequestFailedException exception) when (exception.Status == 404)
        {
            return ConditionalWriteResult.NotFound;
        }
    }

    public async Task<Page<Endorsement>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Endorsements.QueryPageAsync(StorageKeys.NodePartition(target), null, limit, continuationToken, cancellationToken);
        return new Page<Endorsement>([.. page.Items.Select(GraphEntities.ToEndorsement)], page.ContinuationToken);
    }
}
