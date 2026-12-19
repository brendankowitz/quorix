// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeAgentStore : IAgentStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (QxId Agent, DateTimeOffset? UnclaimedUntil)> _handles = [];
    private readonly Dictionary<QxId, Versioned<Agent>> _agents = [];

    public IReadOnlyCollection<Agent> All { get { lock (_gate) { return [.. _agents.Values.Select(v => v.Value)]; } } }

    public Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, DateTimeOffset unclaimedUntil, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_handles.TryGetValue(handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil) holder)
                && holder.Agent != agentId
                && !(holder.UnclaimedUntil is { } until && until < now))
            {
                return Task.FromResult(false);
            }

            if (holder.Agent != agentId)
            {
                _handles[handle.Value] = (agentId, unclaimedUntil);
            }

            return Task.FromResult(true);
        }
    }

    public Task<bool> ConfirmHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_handles.TryGetValue(handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil) holder) || holder.Agent != agentId)
            {
                return Task.FromResult(false);
            }

            _handles[handle.Value] = (agentId, null);
            return Task.FromResult(true);
        }
    }

    /// <summary>When set, the next <see cref="UpdateAsync"/> throws, simulating a crash mid-request.</summary>
    public bool FailNextUpdate { get; set; }

    public Task<WriteOutcome> CreateAsync(Agent agent, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_agents.TryGetValue(agent.Id, out Versioned<Agent>? existing))
            {
                return Task.FromResult(existing.Value == agent ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _agents[agent.Id] = new Versioned<Agent>(agent, VersionCounter.Next());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Versioned<Agent>?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_agents.GetValueOrDefault(agentId));
        }
    }

    public Task<Versioned<Agent>?> GetByHandleAsync(Handle handle, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_handles.TryGetValue(handle.Value, out (QxId Agent, DateTimeOffset? UnclaimedUntil) holder) ? _agents.GetValueOrDefault(holder.Agent) : null);
        }
    }

    public Task<ConditionalWriteResult> UpdateAsync(Agent agent, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailNextUpdate)
            {
                FailNextUpdate = false;
                throw new IOException("Simulated crash before the agent update.");
            }

            if (!_agents.TryGetValue(agent.Id, out Versioned<Agent>? existing))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (existing.Version != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken next = VersionCounter.Next();
            _agents[agent.Id] = new Versioned<Agent>(agent, next);
            return Task.FromResult(ConditionalWriteResult.Updated(next));
        }
    }
}
