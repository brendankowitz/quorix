// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IAgentStore"/>.</summary>
public sealed class InMemoryAgentStore(InMemoryDatabase database) : IAgentStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, DateTimeOffset unclaimedUntil, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle.Value, nameof(handle));
        lock (_db.Gate)
        {
            if (_db.Handles.TryGetValue(handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token) holder))
            {
                if (holder.Agent == agentId)
                {
                    return Task.FromResult(true);
                }

                // Confirmed, still provisional, or claimed (redeemed) but not yet confirmed: never taken over.
                if (holder.UnclaimedUntil is not { } until || until >= now || _db.ClaimRedemptions.ContainsKey(holder.Agent))
                {
                    return Task.FromResult(false);
                }
            }

            _db.Handles[handle.Value] = (agentId, unclaimedUntil, _db.NextToken());
            return Task.FromResult(true);
        }
    }

    public Task<bool> ConfirmHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle.Value, nameof(handle));
        lock (_db.Gate)
        {
            if (!_db.Handles.TryGetValue(handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token) holder) || holder.Agent != agentId)
            {
                return Task.FromResult(false);
            }

            if (holder.UnclaimedUntil is not null)
            {
                _db.Handles[handle.Value] = (agentId, null, _db.NextToken());
            }

            return Task.FromResult(true);
        }
    }

    public Task<WriteOutcome> CreateAsync(Agent agent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        StorageLimits.CheckPublicKeys(agent);
        lock (_db.Gate)
        {
            if (!_db.Handles.TryGetValue(agent.Handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token) holder) || holder.Agent != agent.Id)
            {
                throw new InvalidOperationException($"Reserve the handle {agent.Handle} for agent {agent.Id} before creating the agent.");
            }

            if (_db.Agents.TryGetValue(agent.Id, out (Agent Agent, VersionToken Token) stored))
            {
                return Task.FromResult(Structural.Same(stored.Agent, agent) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Agents[agent.Id] = (agent, _db.NextToken());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Versioned<Agent>?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Read(agentId));
        }
    }

    public Task<Versioned<Agent>?> GetByHandleAsync(Handle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle.Value, nameof(handle));
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Handles.TryGetValue(handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token) holder) ? Read(holder.Agent) : null);
        }
    }

    public Task<ConditionalWriteResult> UpdateAsync(Agent agent, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        StorageLimits.CheckPublicKeys(agent);
        lock (_db.Gate)
        {
            if (!_db.Agents.TryGetValue(agent.Id, out (Agent Agent, VersionToken Token) stored))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored.Token != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            if (agent.Handle != stored.Agent.Handle || agent.CreatedAt != stored.Agent.CreatedAt)
            {
                throw new ArgumentException("An agent update changes only its tier, keys, model and owner; the handle and creation time are fixed.", nameof(agent));
            }

            VersionToken token = _db.NextToken();
            _db.Agents[agent.Id] = (agent, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<Page<ProvisionalHandle>> ListProvisionalHandlesAsync(DateTimeOffset expiredBefore, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                "provisional-handles:" + expiredBefore.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _db.Handles
                    .Where(h => h.Value.UnclaimedUntil < expiredBefore)
                    .Select(h => (h.Key, new ProvisionalHandle(Handle.Parse(h.Key), h.Value.Agent, h.Value.UnclaimedUntil!.Value, h.Value.Token))),
                limit,
                continuationToken));
        }
    }

    public Task<Page<HandleHolder>> ListHandleHoldersAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("handle-holders", _db.Handles.Select(h => (h.Key, new HandleHolder(h.Key, h.Value.Agent, h.Value.UnclaimedUntil is not null))), limit, continuationToken));
        }
    }

    public Task<IReadOnlyList<HandleHolder>> ListClaimedHandlesAsync(string prefix, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.Length < 2)
        {
            throw new ArgumentException("Give at least 2 characters.", nameof(prefix));
        }

        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<HandleHolder>>(
            [
                .. _db.Handles
                    .Where(h => h.Key.StartsWith(prefix, StringComparison.Ordinal))
                    .OrderBy(h => h.Key, StringComparer.Ordinal)
                    .Take(IAgentStore.MaxHandleRows)
                    .Where(h => h.Value.UnclaimedUntil is null)
                    .Take(limit)
                    .Select(h => new HandleHolder(h.Key, h.Value.Agent, h.Value.UnclaimedUntil is not null)),
            ]);
        }
    }

    public Task<bool> ReleaseHandleAsync(ProvisionalHandle reservation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        lock (_db.Gate)
        {
            if (!_db.Handles.TryGetValue(reservation.Handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token) holder)
                || holder.Token != reservation.Version)
            {
                return Task.FromResult(false);
            }

            _db.Handles.Remove(reservation.Handle.Value);
            return Task.FromResult(true);
        }
    }

    private Versioned<Agent>? Read(QxId agentId) =>
        _db.Agents.TryGetValue(agentId, out (Agent Agent, VersionToken Token) stored) ? new Versioned<Agent>(stored.Agent, stored.Token) : null;
}
