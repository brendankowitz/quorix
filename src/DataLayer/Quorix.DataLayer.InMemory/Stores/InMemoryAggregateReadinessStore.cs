// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IAggregateReadinessStore"/>.</summary>
public sealed class InMemoryAggregateReadinessStore(InMemoryDatabase database) : IAggregateReadinessStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<IReadOnlySet<AggregateFamily>> GetReadyAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlySet<AggregateFamily>>(new HashSet<AggregateFamily>(_db.ReadyFamilies));
        }
    }

    public Task<RebuildPass> BeginPassAsync(string job, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        lock (_db.Gate)
        {
            if (!_db.RebuildPasses.TryGetValue(job, out RebuildPass? pass))
            {
                pass = new RebuildPass(Guid.NewGuid().ToString("N"), at);
                _db.RebuildPasses[job] = pass;
            }

            return Task.FromResult(pass);
        }
    }

    public Task FinishPassAsync(string job, RebuildPass pass, IReadOnlyCollection<AggregateFamily> families, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(families);
        lock (_db.Gate)
        {
            // A pass that is no longer the one in progress (the aggregates were dropped meanwhile) proves nothing.
            if (_db.RebuildPasses.TryGetValue(job, out RebuildPass? current) && current == pass)
            {
                _db.ReadyFamilies.UnionWith(families);
                _db.RebuildPasses.Remove(job);
            }

            return Task.CompletedTask;
        }
    }
}
