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
/// <see cref="IVoteStore"/> over the <c>Votes</c> table: partition = target and context hash, row = voting
/// agent, so one vote per agent per target per context is enforced by the key (insert-if-absent, ETag replace).
/// </summary>
public sealed class AzureVoteStore(StorageTables tables) : IVoteStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<Versioned<RelevanceVote>?> GetAsync(RelevanceVoteKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key.ContextHash, nameof(key));
        return await _tables.Votes.GetAsync(StorageKeys.VotePartition(key.Target, key.ContextHash), key.AgentId.ToString(), cancellationToken) is { } row
            ? new Versioned<RelevanceVote>(GraphEntities.ToVote(row), row.Token())
            : null;
    }

    public async Task<bool> TryInsertAsync(RelevanceVote vote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vote);
        return await _tables.Votes.TryAddAsync(GraphEntities.Vote(vote), cancellationToken) is not null;
    }

    public Task<ConditionalWriteResult> ReplaceAsync(RelevanceVote vote, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vote);
        return _tables.Votes.TryReplaceAsync(GraphEntities.Vote(vote), expected, cancellationToken);
    }

    public async Task<Page<RelevanceVote>> ListAsync(NodeRef target, string contextHash, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contextHash);
        Page<TableEntity> page = await _tables.Votes.QueryPageAsync(StorageKeys.VotePartition(target, contextHash), null, limit, continuationToken, cancellationToken);
        return new Page<RelevanceVote>([.. page.Items.Select(GraphEntities.ToVote)], page.ContinuationToken);
    }
}
