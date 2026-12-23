// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IQuotaStore"/>: both counters are checked and consumed under one lock.</summary>
public sealed class InMemoryQuotaStore(InMemoryDatabase database) : IQuotaStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<QuotaDecision> TryConsumeAsync(
        QxId agentId,
        QxId ownerId,
        QuotaKind kind,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        int agentLimit,
        int? ownerLimit,
        Guid? chargeId,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(agentLimit);
        if (ownerLimit is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(limit, nameof(ownerLimit));
        }

        if (windowEnd <= windowStart)
        {
            throw new ArgumentException("The quota window must end after it starts.", nameof(windowEnd));
        }

        lock (_db.Gate)
        {
            var agentKey = (QuotaSubject.Agent, agentId, kind, windowStart);
            var ownerKey = (QuotaSubject.Owner, ownerId, kind, windowStart);
            int agentUsed = _db.Quotas.GetValueOrDefault(agentKey);
            int? ownerUsed = ownerLimit is null ? null : _db.Quotas.GetValueOrDefault(ownerKey);

            if (chargeId is { } held && _db.QuotaCharges.ContainsKey((agentId, kind, held)))
            {
                return Task.FromResult(new QuotaDecision(true, null, agentUsed, ownerUsed, windowEnd));
            }

            if (agentUsed >= agentLimit)
            {
                return Task.FromResult(new QuotaDecision(false, QuotaSubject.Agent, agentUsed, ownerUsed, windowEnd));
            }

            if (ownerUsed >= ownerLimit)
            {
                return Task.FromResult(new QuotaDecision(false, QuotaSubject.Owner, agentUsed, ownerUsed, windowEnd));
            }

            _db.Quotas[agentKey] = ++agentUsed;
            if (ownerUsed is not null)
            {
                _db.Quotas[ownerKey] = (int)++ownerUsed;
            }

            if (chargeId is { } taken)
            {
                _db.QuotaCharges[(agentId, kind, taken)] = windowEnd;
            }

            return Task.FromResult(new QuotaDecision(true, null, agentUsed, ownerUsed, windowEnd));
        }
    }

    public Task PurgeChargesAsync(QxId agentId, QxId? ownerId, DateTimeOffset endedBefore, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            foreach ((QxId, QuotaKind, Guid) charge in _db.QuotaCharges.Where(c => c.Key.Agent == agentId && c.Value <= endedBefore).Select(c => c.Key).Take(IQuotaStore.PurgeBatch).ToList())
            {
                _db.QuotaCharges.Remove(charge);
            }

            return Task.CompletedTask;
        }
    }

    public Task<int> GetUsedAsync(QuotaSubject subject, QxId id, QuotaKind kind, DateTimeOffset windowStart, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Quotas.GetValueOrDefault((subject, id, kind, windowStart)));
        }
    }
}
