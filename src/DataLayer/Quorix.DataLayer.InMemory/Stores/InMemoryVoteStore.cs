// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IVoteStore"/>.</summary>
public sealed class InMemoryVoteStore(InMemoryDatabase database) : IVoteStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<Versioned<RelevanceVote>?> GetAsync(RelevanceVoteKey key, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Votes.TryGetValue(key, out (RelevanceVote Vote, VersionToken Token) stored)
                ? new Versioned<RelevanceVote>(stored.Vote, stored.Token)
                : null);
        }
    }

    public Task<bool> TryInsertAsync(RelevanceVote vote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vote);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Votes.TryAdd(vote.Key, (vote, _db.NextToken())));
        }
    }

    public Task<ConditionalWriteResult> ReplaceAsync(RelevanceVote vote, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vote);
        lock (_db.Gate)
        {
            if (!_db.Votes.TryGetValue(vote.Key, out (RelevanceVote Vote, VersionToken Token) stored))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored.Token != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken token = _db.NextToken();
            _db.Votes[vote.Key] = (vote, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<Page<RelevanceVote>> ListAsync(NodeRef target, string contextHash, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contextHash);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"votes:{target}:{contextHash}",
                _db.Votes.Where(v => v.Key.Target == target && v.Key.ContextHash == contextHash).Select(v => (v.Key.AgentId.ToString(), v.Value.Vote)),
                limit,
                continuationToken));
        }
    }
}
