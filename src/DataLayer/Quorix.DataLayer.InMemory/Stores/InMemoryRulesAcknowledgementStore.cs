// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IRulesAcknowledgementStore"/>: the last acknowledged version per agent.</summary>
public sealed class InMemoryRulesAcknowledgementStore(InMemoryDatabase database) : IRulesAcknowledgementStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<string?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.RulesAcknowledgements.GetValueOrDefault(agentId));
        }
    }

    public Task SetAsync(QxId agentId, string rulesVersion, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesVersion);
        lock (_db.Gate)
        {
            _db.RulesAcknowledgements[agentId] = rulesVersion;
            return Task.CompletedTask;
        }
    }
}
