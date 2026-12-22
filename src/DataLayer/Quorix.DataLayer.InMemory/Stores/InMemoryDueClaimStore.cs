// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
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

    public Task<Page<DueClaim>> ListAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        List(market, before, watches: false, limit, continuationToken);

    public Task<Page<DueClaim>> ListWatchesAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        List(market, before, watches: true, limit, continuationToken);

    private Task<Page<DueClaim>> List(string market, DateOnly before, bool watches, int limit, string? continuationToken)
    {
        OrderKeys.Market(market);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"due:{market}:{(watches ? "w" : string.Empty)}<{before.DayNumber}",
                // Day first, as the Azure partition keys sort: yyyyMMdd, then the row key ('\n' sorts before any key).
                _db.Due.Where(d => d.Key.Market == market && d.Key.Day < before && d.Value.Watches == watches)
                    .Select(d => (d.Key.Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "\n" + d.Key.Key, d.Value)),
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
