// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IEndorsementStore"/>. An update may change only the strength.</summary>
public sealed class InMemoryEndorsementStore(InMemoryDatabase database) : IEndorsementStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> TryAddAsync(Endorsement endorsement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endorsement);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Endorsements.TryAdd((endorsement.Target, endorsement.AgentId), (endorsement, _db.NextToken())));
        }
    }

    public Task<Versioned<Endorsement>?> GetAsync(NodeRef target, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Endorsements.TryGetValue((target, agentId), out (Endorsement Endorsement, VersionToken Token) stored)
                ? new Versioned<Endorsement>(stored.Endorsement, stored.Token)
                : null);
        }
    }

    public Task<ConditionalWriteResult> UpdateAsync(Endorsement endorsement, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endorsement);
        lock (_db.Gate)
        {
            (NodeRef, QxId) key = (endorsement.Target, endorsement.AgentId);
            if (!_db.Endorsements.TryGetValue(key, out (Endorsement Endorsement, VersionToken Token) stored))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored.Token != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            if (endorsement with { Strength = stored.Endorsement.Strength } != stored.Endorsement)
            {
                throw new ArgumentException("An endorsement update changes only its strength; the owner and creation time are fixed.", nameof(endorsement));
            }

            VersionToken token = _db.NextToken();
            _db.Endorsements[key] = (endorsement, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<Page<Endorsement>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"endorsements:{target}",
                _db.Endorsements.Where(e => e.Key.Target == target).Select(e => (e.Key.Agent.ToString(), e.Value.Endorsement)),
                limit,
                continuationToken));
        }
    }
}
