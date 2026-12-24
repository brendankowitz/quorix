// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>
/// Agents and handles, following the storage contract: a takeover needs an expired provisional reservation
/// whose holder was never claimed, creating an agent needs its handle reserved, a replay is compared by
/// content, and owner changes are reported to <see cref="OwnerChanged"/> (the owner store's agent rows).
/// </summary>
internal sealed class FakeAgentStore(FakeAgentClaimStore claims) : IAgentStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HandleRow> _handles = [];
    private readonly Dictionary<QxId, Versioned<Agent>> _agents = [];

    public IReadOnlyCollection<Agent> All { get { lock (_gate) { return [.. _agents.Values.Select(v => v.Value)]; } } }

    public Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, DateTimeOffset unclaimedUntil, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_handles.TryGetValue(handle.Value, out HandleRow holder)
                && holder.Agent != agentId
                && !(holder.UnclaimedUntil is { } until && until < now && !claims.IsRedeemed(holder.Agent)))
            {
                return Task.FromResult(false);
            }

            if (holder.Agent != agentId)
            {
                _handles[handle.Value] = new HandleRow(agentId, unclaimedUntil, VersionCounter.Next());
            }

            return Task.FromResult(true);
        }
    }

    public Task<bool> ConfirmHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_handles.TryGetValue(handle.Value, out HandleRow holder) || holder.Agent != agentId)
            {
                return Task.FromResult(false);
            }

            if (holder.UnclaimedUntil is not null)
            {
                _handles[handle.Value] = new HandleRow(agentId, null, VersionCounter.Next());
            }

            return Task.FromResult(true);
        }
    }

    /// <summary>When set, the next <see cref="UpdateAsync"/> throws, simulating a crash mid-request.</summary>
    public bool FailNextUpdate { get; set; }

    /// <summary>When set, the next <see cref="UpdateAsync"/> of an agent it matches throws, then it clears.</summary>
    public Func<Agent, bool>? FailNextUpdateOf { get; set; }

    /// <summary>When set, the next update commits the profile and then throws before the owner-list write.</summary>
    public bool FailNextOwnerListing { get; set; }

    /// <summary>
    /// Called with (agent, previous owner, new owner) after every write of an owned agent, as the real store
    /// rewrites the owner's list row on every update.
    /// </summary>
    public Action<QxId, QxId?, QxId?>? OwnerChanged { get; set; }

    public Task<WriteOutcome> CreateAsync(Agent agent, CancellationToken cancellationToken)
    {
        WriteOutcome outcome;
        lock (_gate)
        {
            if (!_handles.TryGetValue(agent.Handle.Value, out HandleRow holder) || holder.Agent != agent.Id)
            {
                throw new InvalidOperationException($"Reserve the handle {agent.Handle} for agent {agent.Id} before creating the agent.");
            }

            if (_agents.TryGetValue(agent.Id, out Versioned<Agent>? existing))
            {
                outcome = StructuralEquality.Same(existing.Value, agent) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
            }
            else
            {
                _agents[agent.Id] = new Versioned<Agent>(agent, VersionCounter.Next());
                outcome = WriteOutcome.Created;
            }
        }

        if (outcome != WriteOutcome.Conflict && agent.OwnerId is not null)
        {
            OwnerChanged?.Invoke(agent.Id, null, agent.OwnerId);
        }

        return Task.FromResult(outcome);
    }

    /// <summary>Runs whenever an agent is read, before the answer is given.</summary>
    public Action<QxId>? OnGet { get; set; }

    public Task<Versioned<Agent>?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        OnGet?.Invoke(agentId);
        if (FailReadOf is { } fail && fail.Agent == agentId)
        {
            throw fail.Failure;
        }

        lock (_gate)
        {
            return Task.FromResult(agentId == LostAgent ? null : _agents.GetValueOrDefault(agentId));
        }
    }

    public Task<Versioned<Agent>?> GetByHandleAsync(Handle handle, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailReadOf is { } fail && _handles.TryGetValue(handle.Value, out HandleRow failing) && failing.Agent == fail.Agent)
            {
                throw fail.Failure;
            }

            return Task.FromResult(_handles.TryGetValue(handle.Value, out HandleRow holder) ? _agents.GetValueOrDefault(holder.Agent) : null);
        }
    }

    /// <summary>Runs once before the next update of an agent it matches, as a change landing between a read and its write.</summary>
    public (Func<Agent, bool> When, Func<Task> Run)? BeforeNextUpdateOf { get; set; }

    public async Task<ConditionalWriteResult> UpdateAsync(Agent agent, VersionToken expected, CancellationToken cancellationToken)
    {
        if (BeforeNextUpdateOf is { } before && before.When(agent))
        {
            BeforeNextUpdateOf = null;
            await before.Run();
        }

        return Update(agent, expected);
    }

    private ConditionalWriteResult Update(Agent agent, VersionToken expected)
    {
        lock (_gate)
        {
            if (FailNextUpdate)
            {
                FailNextUpdate = false;
                throw new IOException("Simulated crash before the agent update.");
            }

            if (FailNextUpdateOf is { } failWhen && failWhen(agent))
            {
                FailNextUpdateOf = null;
                throw new IOException("Simulated crash before the agent update.");
            }

            if (!_agents.TryGetValue(agent.Id, out Versioned<Agent>? existing))
            {
                return ConditionalWriteResult.NotFound;
            }

            if (existing.Version != expected)
            {
                return ConditionalWriteResult.PreconditionFailed;
            }

            VersionToken next = VersionCounter.Next();
            _agents[agent.Id] = new Versioned<Agent>(agent, next);
            if (FailNextOwnerListing)
            {
                FailNextOwnerListing = false;
                throw new IOException("Simulated crash after the profile write, before the owner list row.");
            }

            if (agent.OwnerId is not null || agent.OwnerId != existing.Value.OwnerId)
            {
                OwnerChanged?.Invoke(agent.Id, existing.Value.OwnerId, agent.OwnerId);
            }

            return ConditionalWriteResult.Updated(next);
        }
    }

    /// <summary>Runs once before the next provisional-handle listing, as another run landing first.</summary>
    public Func<Task>? BeforeNextProvisionalList { get; set; }

    /// <summary>Provisional-handle listings still to answer with no rows and a token, as a scanning store may.</summary>
    public int EmptyProvisionalPages { get; set; }

    /// <summary>Provisional-handle listings answered so far.</summary>
    public int ProvisionalListings { get; private set; }

    public async Task<Page<ProvisionalHandle>> ListProvisionalHandlesAsync(DateTimeOffset expiredBefore, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Func<Task>? before = BeforeNextProvisionalList;
        BeforeNextProvisionalList = null;
        if (before is not null)
        {
            await before();
        }

        lock (_gate)
        {
            ProvisionalListings++;
            if (EmptyProvisionalPages > 0)
            {
                EmptyProvisionalPages--;

                // "!" sorts before every handle, so it resumes from the start.
                return new Page<ProvisionalHandle>([], continuationToken ?? "!");
            }

            // Keyed like the stores: the token is the last handle returned, so releases behind it skip nothing.
            List<ProvisionalHandle> matches = [.. _handles
                .Where(h => h.Value.UnclaimedUntil is { } until && until < expiredBefore)
                .Where(h => continuationToken is null || string.CompareOrdinal(h.Key, continuationToken) > 0)
                .OrderBy(h => h.Key, StringComparer.Ordinal)
                .Select(h => new ProvisionalHandle(Handle.Parse(h.Key), h.Value.Agent, h.Value.UnclaimedUntil!.Value, h.Value.Token))];
            List<ProvisionalHandle> page = [.. matches.Take(limit)];
            return new Page<ProvisionalHandle>(page, matches.Count > limit ? page[^1].Handle.Value : null);
        }
    }

    /// <summary>Handle-holder listings still to answer with no rows and a token, as a scanning store may.</summary>
    public int EmptyHolderPages { get; set; }

    /// <summary>Handle-holder listings answered so far.</summary>
    public int HolderListings { get; private set; }

    /// <summary>When set, the row of this handle no longer names its agent.</summary>
    public string? DamagedHandle { get; set; }

    /// <summary>When set, this agent reads as not stored.</summary>
    public QxId? LostAgent { get; set; }

    /// <summary>When set, reading this agent throws the exception.</summary>
    public (QxId Agent, Exception Failure)? FailReadOf { get; set; }

    public Task<Page<HandleHolder>> ListHandleHoldersAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            HolderListings++;
            if (EmptyHolderPages > 0)
            {
                EmptyHolderPages--;

                // "!" sorts before every handle, so it resumes from the start.
                return Task.FromResult(new Page<HandleHolder>([], continuationToken ?? "!"));
            }

            return Task.FromResult(FakePaging.Read(_handles.Select(h => (h.Key, new HandleHolder(h.Key, h.Key == DamagedHandle ? null : h.Value.Agent, h.Value.UnclaimedUntil is not null))), limit, continuationToken));
        }
    }

    public Task<IReadOnlyList<HandleHolder>> ListClaimedHandlesAsync(string prefix, int limit, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<HandleHolder>>(
            [
                .. _handles
                    .Where(h => h.Key.StartsWith(prefix, StringComparison.Ordinal))
                    .OrderBy(h => h.Key, StringComparer.Ordinal)
                    .Take(IAgentStore.MaxHandleRows)
                    .Where(h => h.Value.UnclaimedUntil is null)
                    .Take(limit)
                    .Select(h => new HandleHolder(h.Key, h.Key == DamagedHandle ? null : h.Value.Agent, h.Value.UnclaimedUntil is not null)),
            ]);
        }
    }

    /// <summary>Runs once before the next handle release, as another run landing between a read and the release.</summary>
    public Func<Task>? BeforeNextHandleRelease { get; set; }

    public async Task<bool> ReleaseHandleAsync(ProvisionalHandle reservation, CancellationToken cancellationToken)
    {
        if (BeforeNextHandleRelease is { } before)
        {
            BeforeNextHandleRelease = null;
            await before();
        }

        return await ReleaseHandle(reservation);
    }

    private Task<bool> ReleaseHandle(ProvisionalHandle reservation)
    {
        lock (_gate)
        {
            if (!_handles.TryGetValue(reservation.Handle.Value, out HandleRow holder) || holder.Token != reservation.Version)
            {
                return Task.FromResult(false);
            }

            _handles.Remove(reservation.Handle.Value);
            return Task.FromResult(true);
        }
    }

    private readonly record struct HandleRow(QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token);
}
