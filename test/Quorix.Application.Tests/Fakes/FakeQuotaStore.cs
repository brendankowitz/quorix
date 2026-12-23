// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>Both-or-neither consumption under one lock, as the contract requires.</summary>
internal sealed class FakeQuotaStore : IQuotaStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(QxId, QuotaKind, DateTimeOffset), int> _agentCounts = [];
    private readonly Dictionary<(QxId, QuotaKind, DateTimeOffset), int> _ownerCounts = [];
    private readonly HashSet<(QxId, QuotaKind, Guid)> _charges = [];

    public int AgentUsed(QxId agentId, QuotaKind kind, DateTimeOffset windowStart)
    {
        lock (_gate)
        {
            return _agentCounts.GetValueOrDefault((agentId, kind, windowStart));
        }
    }

    public int OwnerUsed(QxId ownerId, QuotaKind kind, DateTimeOffset windowStart)
    {
        lock (_gate)
        {
            return _ownerCounts.GetValueOrDefault((ownerId, kind, windowStart));
        }
    }

    public Task<QuotaDecision> TryConsumeAsync(QxId agentId, QxId ownerId, QuotaKind kind, DateTimeOffset windowStart, DateTimeOffset windowEnd, int agentLimit, int? ownerLimit, Guid? chargeId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            int agent = _agentCounts.GetValueOrDefault((agentId, kind, windowStart));
            int? owner = ownerLimit is null ? null : _ownerCounts.GetValueOrDefault((ownerId, kind, windowStart));
            if (chargeId is { } held && _charges.Contains((agentId, kind, held)))
            {
                return Task.FromResult(new QuotaDecision(true, null, agent, owner, windowEnd));
            }

            if (agent >= agentLimit)
            {
                return Task.FromResult(new QuotaDecision(false, QuotaSubject.Agent, agent, owner, windowEnd));
            }

            if (ownerLimit is { } cap && owner >= cap)
            {
                return Task.FromResult(new QuotaDecision(false, QuotaSubject.Owner, agent, owner, windowEnd));
            }

            _agentCounts[(agentId, kind, windowStart)] = agent + 1;
            if (chargeId is { } taken)
            {
                _charges.Add((agentId, kind, taken));
            }

            if (ownerLimit is not null)
            {
                _ownerCounts[(ownerId, kind, windowStart)] = owner!.Value + 1;
            }

            return Task.FromResult(new QuotaDecision(true, null, agent + 1, owner + 1, windowEnd));
        }
    }

    public Task PurgeChargesAsync(QxId agentId, QxId? ownerId, DateTimeOffset endedBefore, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<int> GetUsedAsync(QuotaSubject subject, QxId id, QuotaKind kind, DateTimeOffset windowStart, CancellationToken cancellationToken) =>
        Task.FromResult(subject == QuotaSubject.Agent ? AgentUsed(id, kind, windowStart) : OwnerUsed(id, kind, windowStart));
}
