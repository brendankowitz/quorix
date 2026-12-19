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

    public Task<OwnerDirections> GetOwnerAsync(InstrumentRef instrument, QxId ownerId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            OwnerReads++;
            // Each entry's committed side while it contributes, and its pending sides: until each lapses, and after
            // that while its version is stored.
            (MarketSide Side, DateTimeOffset Until)[] sides =
            [
                .. _db.Directions.Values
                    .Where(e => e.Instrument == instrument && e.OwnerId == ownerId && e.Contributes)
                    .Select(e => (e.Side, e.ExpiresAt)),
                .. _db.Directions.Values
                    .Where(e => e.Instrument == instrument)
                    .SelectMany(e => e.ContributingPending.Select(p => (e.ThesisId, Pending: p)))
                    .Where(p => p.Pending.OwnerId == ownerId && (p.Pending.LapsesAt > asOf || IsStored(p.ThesisId, p.Pending.Version)))
                    .Select(p => (p.Pending.Side, p.Pending.Until)),
            ];
            return Task.FromResult(new OwnerDirections(Latest(sides, MarketSide.Bull), Latest(sides, MarketSide.Bear)));
        }
    }

    private bool IsStored(QxId thesisId, int version) => _db.Theses.TryGetValue(thesisId, out var versions) && versions.ContainsKey(version);

    private static DateTimeOffset? Latest((MarketSide Side, DateTimeOffset Until)[] sides, MarketSide side) =>
        sides.Where(s => s.Side == side).Select(s => (DateTimeOffset?)s.Until).Max();
}
