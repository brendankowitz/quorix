// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IDirectionStore"/>.</summary>
public sealed class InMemoryDirectionStore(InMemoryDatabase database) : IDirectionStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<AggregateWrite> ApplyAsync(DirectionEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_db.Gate)
        {
            (InstrumentRef, QxId) key = (entry.Instrument, entry.ThesisId);
            (DirectionEntry merged, AggregateWrite result) = DirectionMerge.Merge(_db.Directions.GetValueOrDefault(key), entry);
            _db.Directions[key] = merged;
            return Task.FromResult(result);
        }
    }

    /// <summary>How many owner summaries were read, for tests.</summary>
    public int OwnerReads { get; private set; }

    public Task<OwnerDirections> GetOwnerAsync(InstrumentRef instrument, QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            OwnerReads++;
            DirectionEntry[] contributing = [.. _db.Directions.Values.Where(e => e.Instrument == instrument && e.OwnerId == ownerId && e.Contributes)];
            return Task.FromResult(new OwnerDirections(Latest(contributing, MarketSide.Bull), Latest(contributing, MarketSide.Bear)));
        }
    }

    private static DateTimeOffset? Latest(DirectionEntry[] entries, MarketSide side) =>
        entries.Where(e => e.Side == side).Select(e => (DateTimeOffset?)e.ExpiresAt).Max();
}
