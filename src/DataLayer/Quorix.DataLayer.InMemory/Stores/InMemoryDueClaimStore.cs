// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IDueClaimStore"/>.</summary>
public sealed class InMemoryDueClaimStore(InMemoryDatabase database) : IDueClaimStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task AddAsync(DueClaim due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        OrderKeys.Market(due.Market);
        lock (_db.Gate)
        {
            _db.Due[(due.Market, due.Date, due.Key)] = due;
        }

        return Task.CompletedTask;
    }

    public Task<Page<DueClaim>> ListAsync(string market, DateOnly day, DateTimeOffset dueBy, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        OrderKeys.Market(market);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"due:{market}:{day.DayNumber}:{dueBy.UtcTicks}",
                _db.Due.Where(d => d.Key.Market == market && d.Key.Day == day && d.Value.IsDueBy(dueBy)).Select(d => (d.Key.Key, d.Value)),
                limit,
                continuationToken));
        }
    }

    public Task RemoveAsync(DueClaim due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        OrderKeys.Market(due.Market);
        lock (_db.Gate)
        {
            _db.Due.Remove((due.Market, due.Date, due.Key));
        }

        return Task.CompletedTask;
    }
}
