// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeVoteStore : IVoteStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<RelevanceVoteKey, Versioned<RelevanceVote>> _votes = [];

    public IReadOnlyCollection<RelevanceVote> All { get { lock (_gate) { return [.. _votes.Values.Select(v => v.Value)]; } } }

    public Task<Versioned<RelevanceVote>?> GetAsync(RelevanceVoteKey key, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_votes.GetValueOrDefault(key));
        }
    }

    public Task<bool> TryInsertAsync(RelevanceVote vote, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_votes.TryAdd(vote.Key, new Versioned<RelevanceVote>(vote, VersionCounter.Next())));
        }
    }

    public Task<ConditionalWriteResult> ReplaceAsync(RelevanceVote vote, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_votes.TryGetValue(vote.Key, out Versioned<RelevanceVote>? current))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (current.Version != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken next = VersionCounter.Next();
            _votes[vote.Key] = new Versioned<RelevanceVote>(vote, next);
            return Task.FromResult(ConditionalWriteResult.Updated(next));
        }
    }

    public Task<Page<RelevanceVote>> ListAsync(NodeRef target, string contextHash, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<RelevanceVote>([.. All.Where(v => v.Target == target && v.Context.Hash == contextHash)], null));
}
