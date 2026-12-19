// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IIdempotencyStore"/>.</summary>
public sealed class InMemoryIdempotencyStore(InMemoryDatabase database) : IIdempotencyStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            List<(QxId, ContentHash)> expired = [.. _db.Idempotency
                .Where(e => e.Key.Item1 == agentId && e.Value.Record.ExpiresAt <= now)
                .Select(e => e.Key)
                .Take(IIdempotencyStore.PurgeBatch)];
            foreach ((QxId, ContentHash) key in expired)
            {
                _db.Idempotency.Remove(key);
            }

            return Task.FromResult(expired.Count);
        }
    }

    public Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pending);
        lock (_db.Gate)
        {
            (QxId, ContentHash) key = (pending.AgentId, pending.Key);
            if (_db.Idempotency.TryGetValue(key, out (IdempotencyRecord Record, VersionToken Token) stored) && stored.Record.ExpiresAt > now)
            {
                return Task.FromResult(new IdempotencyStart(false, new Versioned<IdempotencyRecord>(stored.Record, stored.Token)));
            }

            VersionToken token = _db.NextToken();
            _db.Idempotency[key] = (pending, token);
            return Task.FromResult(new IdempotencyStart(true, new Versioned<IdempotencyRecord>(pending, token)));
        }
    }

    public Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completed);
        lock (_db.Gate)
        {
            (QxId, ContentHash) key = (completed.AgentId, completed.Key);
            if (!_db.Idempotency.TryGetValue(key, out (IdempotencyRecord Record, VersionToken Token) stored))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored.Token != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken token = _db.NextToken();
            _db.Idempotency[key] = (completed, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.Idempotency.TryGetValue((agentId, key), out (IdempotencyRecord Record, VersionToken Token) stored) && stored.Token == expected)
            {
                _db.Idempotency.Remove((agentId, key));
            }

            return Task.CompletedTask;
        }
    }
}
