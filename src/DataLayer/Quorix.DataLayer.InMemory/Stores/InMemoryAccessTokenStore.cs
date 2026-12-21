// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IAccessTokenStore"/>.</summary>
public sealed class InMemoryAccessTokenStore(InMemoryDatabase database) : IAccessTokenStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> TryAddAsync(AccessTokenRecord token, int maxLive, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLive);
        lock (_db.Gate)
        {
            if (_db.AccessTokens.ContainsKey((token.AgentId, token.TokenHash)))
            {
                throw new InvalidOperationException("A fresh access token collided with a stored one; the random source is broken.");
            }

            if (_db.AccessTokens.Count(t => t.Key.Agent == token.AgentId && t.Value.ExpiresAt > now) >= maxLive)
            {
                return Task.FromResult(false);
            }

            _db.AccessTokens[(token.AgentId, token.TokenHash)] = token;
            return Task.FromResult(true);
        }
    }

    public Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.AccessTokens.GetValueOrDefault((agentId, tokenHash)));
        }
    }

    public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            List<(QxId, ContentHash)> mine = [.. _db.AccessTokens.Where(t => t.Key.Agent == agentId).Select(t => t.Key)];
            int live = 0;
            foreach ((QxId, ContentHash) key in mine)
            {
                if (_db.AccessTokens[key].ExpiresAt <= now)
                {
                    _db.AccessTokens.Remove(key);
                }
                else
                {
                    live++;
                }
            }

            return Task.FromResult(live);
        }
    }

    public Task<bool> TryRemoveAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.AccessTokens.Remove((agentId, tokenHash)));
        }
    }
}
